using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using TiaMcp.Logic.Runtime;

namespace TiaMcp.Offline.Tests
{
    public sealed class PlcPlantModelTests
    {
        private sealed class Fixture
        {
            public readonly PlcPlantModel Model;
            public readonly Dictionary<string, (string Type, object? Value)> Tags = new();
            public Fixture(string component, int cycleMs = 10)
            {
                var spec = JsonNode.Parse("{\"cycleMs\":" + cycleMs + ",\"components\":[" + component + "]}");
                Model = new PlcPlantModel.Definition(spec).Create();
            }
            public JsonNode State => Model.Data["components"]![0]!["state"]!;
            public Dictionary<string, object> Step() => Model.Advance(Tags).ToDictionary(p => p.Key, p => p.Value);
            public void Fault(string mode) => Model.SetFault("m", mode);
        }

        [Theory, InlineData(false), InlineData(true)]
        public void Feedback_initializes_settled_resets_interrupted_delays_and_applies_faults(bool invert)
        {
            var f = new Fixture("""
                {"id":"m","kind":"feedback","command":"cmd","feedback":"fb","onDelayMs":20,"offDelayMs":21,"invert":
                """ + (invert ? "true}" : "false}"));
            void Command(bool on) => f.Tags["cmd"] = ("Bool", on ^ invert);
            Command(true);
            f.Tags["fb"] = ("Bool", false);
            Assert.Equal(true, f.Step()["fb"]);
            Command(false);
            Assert.Empty(f.Step());
            Assert.Empty(f.Step());
            Command(true);
            Assert.Empty(f.Step());
            Command(false);
            Assert.Empty(f.Step());
            Assert.Empty(f.Step());
            Assert.Equal(false, f.Step()["fb"]);
            Command(true);
            Assert.Empty(f.Step());
            Assert.Equal(true, f.Step()["fb"]);
            f.Fault("stuckOff");
            Assert.Equal(false, f.Step()["fb"]);
            Command(false);
            f.Fault("stuckOn");
            Assert.Equal(true, f.Step()["fb"]);
            Assert.Empty(f.Step());
            Assert.Empty(f.Step());
            f.Fault("none");
            Assert.Equal(false, f.Step()["fb"]);
            Assert.False((bool?)f.State["feedback"]);
        }

        [Fact]
        public void Cylinder_moves_in_integer_milliseconds_and_handles_holds_and_sensor_faults()
        {
            var f = new Fixture("""
                {"id":"m","kind":"cylinder","extend":"e","retract":"r","extendedSensor":"out","retractedSensor":"in","travelMs":25,"initial":"extended"}
                """);
            f.Tags["e"] = f.Tags["r"] = f.Tags["out"] = f.Tags["in"] = ("Bool", false);
            Assert.Equal(true, f.Step()["out"]);
            Assert.Empty(f.Step());
            f.Tags["r"] = ("Bool", true);
            Assert.Equal(false, f.Step()["out"]);
            Assert.Equal(15, (int?)f.State["positionMs"]);
            f.Tags["e"] = ("Bool", true);
            Assert.Empty(f.Step());
            f.Fault("jammed");
            f.Tags["e"] = ("Bool", false);
            Assert.Empty(f.Step());
            Assert.Equal(15, (int?)f.State["positionMs"]);
            f.Fault("bothSensors");
            var both = f.Step();
            Assert.Equal(true, both["in"]);
            Assert.Equal(true, both["out"]);
            Assert.Equal(5, (int?)f.State["positionMs"]);
            f.Fault("sensorLost");
            var lost = f.Step();
            Assert.Equal(false, lost["in"]);
            Assert.Equal(false, lost["out"]);
            Assert.Equal(0, (int?)f.State["positionMs"]);
            f.Fault("none");
            Assert.Equal(true, f.Step()["in"]);
            f.Tags["e"] = ("Bool", true);
            f.Tags["r"] = ("Bool", false);
            Assert.Equal(false, f.Step()["in"]);
            Assert.Empty(f.Step());
            Assert.Equal(true, f.Step()["out"]);
            Assert.Equal(25, (int?)f.State["positionMs"]);
        }

        [Fact]
        public void Spring_return_cylinder_reverses_mid_travel_when_the_command_drops()
        {
            var f = new Fixture("""{"kind":"cylinder","id":"m","extend":"e","retractedSensor":"in","travelMs":25}""");
            f.Tags["e"] = ("Bool", true);
            f.Tags["in"] = ("Bool", false);
            Assert.Equal(true, f.Step()["in"]);
            Assert.Equal(false, f.Step()["in"]);
            Assert.Empty(f.Step());
            Assert.Equal(20, (int?)f.State["positionMs"]);
            f.Tags["e"] = ("Bool", false);
            Assert.Empty(f.Step());
            Assert.Equal(10, (int?)f.State["positionMs"]);
            Assert.Equal(true, f.Step()["in"]);
            Assert.Empty(f.Step());
            Assert.Equal(0, (int?)f.State["positionMs"]);
        }

        [Fact]
        public void First_order_lag_matches_exponential_response_over_two_time_constants_and_freezes()
        {
            var f = new Fixture("""{"id":"m","kind":"lag","mode":"firstOrder","input":"u","output":"y","gain":2,"timeConstantMs":10}""");
            f.Tags["u"] = ("Int32", 5);
            f.Tags["y"] = ("Double", 0d);
            Assert.Equal(0.0, f.Step()["y"]);
            Assert.Equal(6.321205588285577, Assert.IsType<double>(f.Step()["y"]), 12);
            f.Fault("frozen");
            Assert.Empty(f.Step());
            f.Fault("none");
            Assert.Equal(8.646647167633873, Assert.IsType<double>(f.Step()["y"]), 12);
            Assert.Equal(8.646647167633873, (double)f.State["value"]!, 12);
        }

        [Theory, InlineData("Int16", -1, -1), InlineData("Int32", 1, 1), InlineData("UInt16", 1, 1)]
        public void Integrator_rounds_half_away_from_zero_once_then_clamps(string type, int sign, int first)
        {
            var f = new Fixture("""
                {"id":"m","kind":"lag","mode":"integrator","input":"u","output":"y","gain":2,"ratePerSecond":25,"min":-1.25,"max":1.25}
                """);
            f.Tags["u"] = ("Float", (float)sign);
            f.Tags["y"] = (type, 0);
            Assert.Equal(0, Convert.ToInt32(f.Step()["y"]));
            var changed = f.Step()["y"];
            Assert.Equal(type, changed.GetType().Name);
            Assert.Equal(first, Convert.ToInt32(changed));
            Assert.Equal(sign * 0.5, (double?)f.State["value"]);
            Assert.Empty(f.Step());
            Assert.Empty(f.Step());
            Assert.Equal(sign * 1.25, (double?)f.State["value"]);
        }

        [Fact]
        public void Real_output_is_quantized_before_change_detection()
        {
            var f = new Fixture("""{"id":"m","kind":"lag","mode":"integrator","input":"u","output":"y","ratePerSecond":1,"initial":16777216}""", 1000);
            f.Tags["u"] = ("Double", 1d);
            f.Tags["y"] = ("Float", 0f);
            Assert.Equal(16777216f, f.Step()["y"]);
            Assert.Empty(f.Step());
            Assert.Equal(16777218f, f.Step()["y"]);
        }

        private static Fixture Drive(string speedType = "Int16", int rampMs = 100)
        {
            var f = new Fixture("""
                {"id":"m","kind":"profidrive","stw1":"control","zsw1":"status","nsoll":"target","nist":"speed","rampMs":
                """ + rampMs + "}");
            f.Tags["control"] = ("UInt16", (ushort)0x47e);
            f.Tags["status"] = ("Int16", (short)0);
            f.Tags["target"] = (speedType, speedType == "Int16" ? (object)(short)-0x4000 : (ushort)0xc000);
            f.Tags["speed"] = (speedType, 0);
            return f;
        }

        [Theory, InlineData("Int16"), InlineData("UInt16")]
        public void Drive_handshake_takes_one_transition_per_cycle_and_preserves_signed_speed(string type)
        {
            var f = Drive(type, 40);
            void Check(int command, string state, int status, int speed)
            {
                f.Tags["control"] = ("UInt16", (ushort)command);
                var writes = f.Step();
                Assert.Equal(state, (string?)f.State["state"]);
                Assert.Equal(status, (int?)f.State["zsw1"]);
                Assert.Equal(speed, (int?)f.State["nist"]);
                if (writes.TryGetValue("speed", out var written))
                {
                    Assert.Equal(type, written.GetType().Name);
                    Assert.Equal(type == "UInt16" ? unchecked((ushort)speed) : speed, Convert.ToInt32(written));
                }
            }
            Check(0x47e, "S1", 0x270, 0);
            Check(0x47e, "S2", 0x231, 0);
            Check(0x47f, "S3", 0x233, 0);
            Check(0x47f, "S4", 0x237, -4096);
            Check(0x45f, "S4", 0x237, -4096); // bit 5 freezes the ramp
            Check(0x47f, "S4", 0x237, -8192);
            Check(0x47f, "S4", 0x237, -12288);
            Check(0x47f, "S4", 0x737, -16384);
            Check(0x000, "S4", 0x537, -16384); // the last setpoint and state hold without PLC control
            Check(0x46f, "S4", 0x237, -12288); // bit 4 withdraws the setpoint
            Check(0x43f, "S4", 0x237, -8192);  // bit 6 withdraws the setpoint
            Check(0x477, "S3", 0x233, -4096);
            Check(0x47e, "S2", 0x231, 0);
            Check(0x477, "S3", 0x233, 0);
            Check(0x000, "S3", 0x33, 0);       // control by PLC withdrawn
            Check(0x47d, "S1", 0x260, 0);      // OFF2
            Check(0x47e, "S2", 0x231, 0);
            Check(0x47b, "S1", 0x250, 0);      // OFF3
        }

        [Fact]
        public void Fault_after_PLC_releases_control_immediately_reports_the_latched_status()
        {
            var f = Drive();
            f.Step();
            f.Step();
            f.Tags["control"] = ("UInt16", (ushort)0);
            f.Step();
            f.Fault("fault");
            Assert.Equal("fault", (string?)f.State["state"]);
            Assert.Equal(0x078, (int?)f.State["zsw1"]);
        }

        [Fact]
        public void Drive_holds_status_bits_when_the_PLC_releases_control()
        {
            var f = Drive();
            Assert.Equal((short)0x270, f.Step()["status"]);
            Assert.Equal((short)0x231, f.Step()["status"]);
            f.Tags["control"] = ("UInt16", (ushort)0);
            Assert.Equal((short)0x031, f.Step()["status"]);
            Assert.Equal("S2", (string?)f.State["state"]);
        }

        [Fact]
        public void Drive_evaluates_the_acknowledge_edge_when_PLC_control_returns()
        {
            var f = Drive();
            f.Fault("fault");
            f.Step();
            f.Fault("none");
            f.Tags["control"] = ("UInt16", (ushort)0x00fe);
            f.Step();
            Assert.Equal("fault", (string?)f.State["state"]);
            f.Tags["control"] = ("UInt16", (ushort)0x04fe);
            Assert.Equal((short)0x270, f.Step()["status"]);
            Assert.Equal("S1", (string?)f.State["state"]);
        }

        [Fact]
        public void Drive_initializes_the_acknowledge_baseline_even_without_PLC_control()
        {
            var f = Drive();
            f.Fault("fault");
            f.Tags["control"] = ("UInt16", (ushort)0x00fe);
            Assert.Equal((short)0x048, f.Step()["status"]);
            f.Fault("none");
            f.Tags["control"] = ("UInt16", (ushort)0x04fe);
            Assert.Equal((short)0x278, f.Step()["status"]);
            Assert.Equal("fault", (string?)f.State["state"]);
        }

        [Fact]
        public void Fault_latches_until_a_fresh_ack_after_clear_and_no_response_holds_all_outputs()
        {
            var f = Drive();
            void Control(int word) => f.Tags["control"] = ("UInt16", (ushort)word);
            f.Fault("fault");
            Control(0x4ff);
            Assert.Equal((short)0x278, f.Step()["status"]);
            f.Fault("none");
            Assert.Empty(f.Step());
            Assert.Equal("fault", (string?)f.State["state"]);
            Control(0x47f);
            Assert.Empty(f.Step());
            Control(0x4ff);
            Assert.Equal((short)0x270, f.Step()["status"]);
            Assert.Empty(f.Step()); // ON must go low before leaving S1
            Control(0x47e);
            Assert.Equal((short)0x231, f.Step()["status"]);
            f.Fault("noResponse");
            Control(0x47f);
            Assert.Empty(f.Step());
            Assert.Equal("S2", (string?)f.State["state"]);
            f.Fault("none");
            Assert.Equal((short)0x233, f.Step()["status"]);
            Assert.Equal((short)-1638, f.Step()["speed"]);
            f.Fault("fault");
            Assert.Equal((short)0, f.Step()["speed"]);
            Assert.Equal("fault", (string?)f.State["state"]);
        }

        [Fact]
        public void Tolerance_and_setpoint_reached_bits_use_internal_speed_before_rounding()
        {
            var f = Drive(rampMs: 20000);
            f.Tags["target"] = ("Int16", (short)25);
            f.Step();
            f.Step();
            f.Tags["control"] = ("UInt16", (ushort)0x47f);
            f.Step();
            Assert.Equal((short)0x337, f.Step()["status"]);
            f.Step();
            var almost = f.Step();
            Assert.Equal((short)25, almost["speed"]); // 24.576
            Assert.False(almost.ContainsKey("status"));
            Assert.Equal((short)0x737, f.Step()["status"]);
        }

        [Fact]
        public void Ramp_reaches_reference_speed_at_the_declared_time_with_fractional_increments()
        {
            var f = Drive(rampMs: 60);
            f.Step();
            f.Step();
            f.Tags["control"] = ("UInt16", (ushort)0x47f);
            f.Step();
            for (int cycle = 1; cycle < 6; cycle++)
            {
                f.Step();
                Assert.Equal(0, (int)f.State["zsw1"]! & 0x400);
            }
            Assert.Equal((short)0x737, f.Step()["status"]);
            Assert.Equal(-16384, (int?)f.State["nist"]);
        }

        [Theory]
        [InlineData("""{"kind":"feedback","id":"m","command":"a","feedback":"b"}""", "a", "Int16")]
        [InlineData("""{"kind":"cylinder","id":"m","extend":"a","extendedSensor":"b","travelMs":1}""", "b", "Float")]
        [InlineData("""{"kind":"lag","id":"m","input":"a","output":"b","mode":"integrator","ratePerSecond":1}""", "a", "Bool")]
        [InlineData("""{"kind":"lag","id":"m","input":"a","output":"b","mode":"integrator","ratePerSecond":1}""", "b", "Int64")]
        [InlineData("""{"kind":"profidrive","id":"m","stw1":"a","zsw1":"b","rampMs":1}""", "a", "Int32")]
        [InlineData("""{"kind":"profidrive","id":"m","stw1":"a","zsw1":"b","nsoll":"c","rampMs":1}""", "c", "Double")]
        public void Initialization_identifies_the_tag_with_an_incompatible_type(string component, string tag, string type)
        {
            var f = new Fixture(component);
            string kind = (string)JsonNode.Parse(component)!["kind"]!;
            string valid = kind == "profidrive" ? "UInt16" : kind == "lag" ? "Double" : "Bool";
            foreach (var name in f.Model.TagsToRead) f.Tags[name] = (name == tag ? type : valid, 0);
            var error = Assert.Throws<InvalidOperationException>(() => f.Step());
            Assert.Contains("'" + tag + "'", error.Message);
            Assert.Contains(type, error.Message);
        }
    }
}
