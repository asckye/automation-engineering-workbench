using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.PlcWorker.Runtime;
using Xunit;
using TiaMcp.Logic.Runtime;
using TiaMcp.OnlineChannels.Runtime;

namespace TiaMcp.Offline.Tests
{
    /// <summary>
    /// PLCSIM Advanced channel, pure part: API probing order, value conversion per primitive type,
    /// comparison with tolerance and scenario parsing. The Siemens assembly is never loaded here.
    /// </summary>
    public sealed class PlcSimAdvancedTests
    {
        [Fact]
        public void Existing_scenario_plan_keeps_its_exact_serialization()
        {
            var scenario = PlcSimAdvancedLogic.ParseScenario("""
                {"instance":"P","mode":"default","steps":[{"write":{"A":1}},{"waitMs":2},{"assert":{"A":1}}]}
                """);
            Assert.Equal(
                """{"instance":"P","mode":"default","stopOnFailure":true,"stepCount":3,"writes":1,"asserts":1,"cycles":0,"waitMs":2,"modeChanges":[]}""",
                PlcSimAdvancedLogic.ScenarioPlan(scenario).ToJsonString());
        }

        [Fact]
        public void WaitUntil_defaults_and_traced_read_bound_are_computed_before_execution()
        {
            var scenario = PlcSimAdvancedLogic.ParseScenario("""
                {"instance":"P","traceTags":["A","B"],"steps":[{"cycles":99000},{"waitUntil":{"B":1}}]}
                """);
            var plan = PlcSimAdvancedLogic.ScenarioPlan(scenario);
            Assert.Equal(1, (int?)plan["waitUntil"]);
            Assert.Equal(200000L, (long?)plan["tracedReadBound"]);
            Assert.Equal("""["A","B"]""", plan["traceTags"]!.ToJsonString());
            Assert.Equal(500, scenario.MaxTraceEvents);
            var poll = PlcSimAdvancedLogic.ParseScenario("""{"instance":"P","mode":"default","steps":[{"waitUntil":{"A":1}}]}""");
            Assert.Equal(10000, poll.Steps.Single().Count);
            Assert.Equal(50, poll.Steps.Single().PollMs);
        }

        [Theory]
        [InlineData("""{"mode":"default","steps":[{"cycles":1}]}""")]
        [InlineData("""{"mode":"default","traceTags":["A"],"steps":[{"waitMs":1}]}""")]
        [InlineData("""{"mode":"default","steps":[{"waitUntil":{"A":1},"maxCycles":1}]}""")]
        [InlineData("""{"steps":[{"waitUntil":{"A":1},"timeoutMs":1}]}""")]
        [InlineData("""{"steps":[{"waitUntil":{"A":1},"pollMs":10}]}""")]
        [InlineData("""{"traceTags":["A","B"],"steps":[{"cycles":99001},{"waitUntil":{"A":1}}]}""")]
        [InlineData("""{"traceTags":[],"steps":[{"cycles":1}]}""")]
        [InlineData("""{"traceTags":["A","A"],"steps":[{"cycles":1}]}""")]
        [InlineData("""{"traceTags":[5],"steps":[{"cycles":1}]}""")]
        [InlineData("""{"steps":[{"waitUntil":{}}]}""")]
        [InlineData("""{"steps":[{"waitUntil":{" ":true}}]}""")]
        [InlineData("""{"steps":[{"waitUntil":{"A":[1]}}]}""")]
        [InlineData("""{"steps":[{"waitUntil":{"A":1},"maxCycles":100001}]}""")]
        [InlineData("""{"maxTraceEvents":2001,"steps":[{"cycles":1}]}""")]
        [InlineData("""{"steps":[{"cycles":1,"waitUntil":{"A":1}}]}""")]
        [InlineData("""{"steps":[{"unknown":true}]}""")]
        public void Invalid_scenarios_are_rejected_by_the_worker_parser(string fields)
            => Assert.ThrowsAny<ArgumentException>(() => PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\"," + fields.Substring(1)));

        [Theory, InlineData(30, true), InlineData(31, false)]
        public void Declared_waits_include_default_poll_timeouts(int extraMs, bool accepted)
        {
            string waits = string.Join(",", Enumerable.Repeat("""{"waitMs":60000}""", 3)
                .Concat(new[] { """{"waitUntil":{"A":1},"timeoutMs":49970}""", """{"waitUntil":{"B":1}}""", "{\"waitMs\":" + extraMs + "}" }));
            var error = Record.Exception(() => PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\",\"mode\":\"default\",\"steps\":[" + waits + "]}"));
            Assert.Equal(accepted, error == null);
        }

        [Theory]
        [InlineData("""{"assert":{"A":1},"waitMs":null,"cycles":null,"waitUntil":null}""", "assert")]
        [InlineData("""{"cycles":2,"write":null,"waitMs":null}""", "cycles")]
        [InlineData("""{"waitMs":1,"assert":null,"waitUntil":null}""", "wait")]
        public void Worker_ignores_explicit_null_companion_kinds(string row, string kind)
        {
            var scenario = PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\",\"steps\":[" + row + "]}");
            Assert.Equal(kind, Assert.Single(scenario.Steps).Kind);
        }

        [Fact]
        public void Worker_refuses_maxTraceEvents_without_traceTags_before_loading()
        {
            int loads = 0;
            var adapter = new PlcSimAdvancedAdapter(_ => { loads++; throw new InvalidOperationException(); });
            var report = adapter.RunPlcSimAdvancedTestScenario("""{"instance":"P","steps":[{"waitMs":1}],"maxTraceEvents":500}""", true, false);
            Assert.False(report.Ok);
            Assert.Equal("InvalidParams", (string?)report.Meta!["status"]);
            Assert.Equal("maxTraceEvents", (string?)report.Meta["parameter"]);
            Assert.False((bool?)report.Meta["mayHaveChanged"]);
            Assert.Equal(0, loads);
        }

        [Theory, InlineData(0), InlineData(2001)]
        public void Traced_scenarios_enforce_event_limit_range(int limit)
        {
            string json = """{"instance":"P","steps":[{"cycles":1}],"traceTags":["A"],"maxTraceEvents":""" + limit + "}";
            Assert.ThrowsAny<ArgumentException>(() => PlcSimAdvancedLogic.ParseScenario(json));
        }

        [Theory, InlineData("default", "none", "lift", "plantModel"), InlineData("singleStep", "frozen", "lift", "steps")]
        [InlineData("singleStep", "jammed", "unknown", "steps")]
        public void Worker_rejects_invalid_models_and_faults_before_loading(string mode, string fault, string id, string field)
        {
            var json = $$"""
                {"instance":"P","mode":"{{mode}}","plantModel":{"cycleMs":1,"components":[
                 {"kind":"cylinder","id":"lift","extend":"A","extendedSensor":"B","travelMs":1}]},
                 "steps":[{"fault":{"component":"{{id}}","mode":"{{fault}}"} }]}
                """;
            int loads = 0;
            var adapter = new PlcSimAdvancedAdapter(_ => { loads++; throw new InvalidOperationException(); });
            var report = adapter.RunPlcSimAdvancedTestScenario(json, true, false);
            Assert.False(report.Ok);
            Assert.Equal("InvalidParams", (string?)report.Meta!["status"]);
            Assert.Equal(field, (string?)report.Meta["parameter"]);
            Assert.Equal(0, loads);
        }

        [Theory, InlineData(32, 2, true), InlineData(33, 1, false), InlineData(22, 3, false)]
        public void Enforces_the_component_and_unique_bound_tag_limits(int count, int bindings, bool accepted)
        {
            var components = new JsonArray();
            for (int i = 0; i < count; i++)
            {
                var c = new JsonObject { ["kind"] = "cylinder", ["id"] = "c" + i, ["travelMs"] = 1,
                    ["extend"] = bindings == 1 ? "shared" : "cmd" + i, ["extendedSensor"] = "sensor" + i };
                if (bindings == 3) c["retract"] = "retract" + i;
                components.Add(c);
            }
            string json = """{"instance":"P","steps":[{"cycles":1}],"plantModel":{"cycleMs":1,"components":""" + components.ToJsonString() + "}}";
            if (accepted) Assert.Equal(64, PlcSimAdvancedLogic.ParseScenario(json).TracedReadBound);
            else Assert.Equal("plantModel",
                Assert.Throws<PlcSimAdvancedLogic.InvalidScenarioFieldException>(() => PlcSimAdvancedLogic.ParseScenario(json)).Field);
        }

        [Theory, InlineData(49000, true), InlineData(49001, false)]
        public void Plan_accounts_for_shared_model_reads_trace_tags_and_default_wait_cycles(int cycles, bool accepted)
        {
            var json = """
                {"instance":"P","traceTags":["A"],"plantModel":{"cycleMs":10000,"components":[
                {"kind":"feedback","id":"one","command":"A","feedback":"B"},{"kind":"feedback","id":"two","command":"A","feedback":"C"}]},
                "steps":[{"waitUntil":{"C":true}},{"cycles":
                """ + cycles + "}]}";
            if (!accepted)
            {
                Assert.Equal("steps", Assert.Throws<PlcSimAdvancedLogic.InvalidScenarioFieldException>(() => PlcSimAdvancedLogic.ParseScenario(json)).Field);
                return;
            }
            var plan = PlcSimAdvancedLogic.ScenarioPlan(PlcSimAdvancedLogic.ParseScenario(json));
            Assert.Equal(200000, (long?)plan["tracedReadBound"]);
            Assert.Equal(0, (int?)plan["faults"]);
            Assert.Equal(2, (int?)plan["plantModel"]!["components"]);
            Assert.Equal(3, (int?)plan["plantModel"]!["boundTags"]);
        }

        [Fact]
        public void A_symbol_both_read_and_written_counts_toward_both_sides_of_the_cycle_budget()
        {
            const string json = """
                {"instance":"P","plantModel":{"cycleMs":1,"components":[
                {"id":"one","kind":"feedback","command":"A","feedback":"B"},{"id":"two","kind":"feedback","command":"B","feedback":"C"}]},
                "steps":[{"cycles":50000}]}
                """;
            var plan = PlcSimAdvancedLogic.ScenarioPlan(PlcSimAdvancedLogic.ParseScenario(json));
            Assert.Equal(4, (int?)plan["plantModel"]!["boundTags"]);
            Assert.Equal(200000L, (long?)plan["tracedReadBound"]);
            Assert.Throws<PlcSimAdvancedLogic.InvalidScenarioFieldException>(() => PlcSimAdvancedLogic.ParseScenario(json.Replace("50000", "50001")));
        }

        internal static void Run(Action<bool, string> check)
        {
            bool Fails(Action action) { try { action(); return false; } catch { return true; } }

            // ---- IInstance.PowerOn returns ERuntimeErrorCode: OK and warnings succeed, every other code fails the action
            check(PlcSimAdvancedLogic.RuntimeErrorFailure("powerOn", "OK") == null && PlcSimAdvancedLogic.RuntimeErrorFailure("run", null) == null, "PowerOn OK and the void actions succeed");
            check(PlcSimAdvancedLogic.RuntimeErrorFailure("powerOn", "WarningTrialModeActive") == null, "a PowerOn warning code keeps the action successful");
            var powerOnFailure = PlcSimAdvancedLogic.RuntimeErrorFailure("powerOn", "Timeout");
            check(powerOnFailure != null && powerOnFailure.Contains("Timeout") && powerOnFailure.Contains("powerOn"), "a PowerOn error code fails the action and names the code");

            // ---- probing order (paths built with the platform separator: the suite also runs on Linux)
            var temp = Path.GetTempPath();
            var root = Path.Combine(temp, "Common Files", "Siemens", "PLCSIMADV", "API");
            var roots = new[] { new KeyValuePair<string, IEnumerable<string>>(root, new[] { Path.Combine(root, "4.0"), Path.Combine(root, "5.0"), Path.Combine(root, "6.0"), Path.Combine(root, "old") }) };
            var explicitDir = Path.Combine(temp, "api");
            var envFile = Path.Combine(temp, "env", PlcSimAdvancedLogic.ApiFileName);
            var probe = PlcSimAdvancedLogic.CandidateApiPaths(explicitDir, envFile, roots);
            check(probe[0] == Path.Combine(explicitDir, PlcSimAdvancedLogic.ApiFileName), "explicit folder first, DLL name appended");
            check(probe[1] == envFile, "environment file second");
            check(probe[2].Contains("6.0") && probe[3].Contains("5.0") && probe[4].Contains("4.0") && probe[5].Contains("old"), "installed folders newest first" + (probe[2].Contains("6.0") && probe[3].Contains("5.0") && probe[4].Contains("4.0") && probe[5].Contains("old") ? "" : ": " + string.Join(" | ", probe.Skip(2))));
            check(PlcSimAdvancedLogic.CandidateApiPaths(null, null, roots).Count == 4, "no explicit/env -> only installed candidates");
            check(PlcSimAdvancedLogic.CandidateApiPaths(explicitDir, explicitDir + Path.DirectorySeparatorChar, roots).Count == 5, "duplicates collapse");
            check(PlcSimAdvancedLogic.VersionKey("6.0") > PlcSimAdvancedLogic.VersionKey("5.1") && PlcSimAdvancedLogic.VersionKey("x") == new Version(0, 0), "version folder ordering");

            // ---- actions / names
            check(PlcSimAdvancedLogic.NormalizeAction("POWERON") == "powerOn", "actions are case-insensitive");
            check(Fails(() => PlcSimAdvancedLogic.NormalizeAction("reboot")), "[sentinel] unknown action refused");
            check(Fails(() => PlcSimAdvancedLogic.RequireInstanceName("a\\b")) && Fails(() => PlcSimAdvancedLogic.RequireInstanceName("a/b")) && PlcSimAdvancedLogic.RequireInstanceName(" PLC_1 ") == "PLC_1", "instance name validation");

            // ---- 2.7.51 network mode mapping (PLCSIM Advanced 6+: IInstance.CommunicationInterface is read-only, the choice is SimulationRuntimeManager.NetworkMode)
            check(PlcSimAdvancedLogic.NetworkModeFor("Softbus", "TCPIPMultipleAdapter") == "Softbus" && PlcSimAdvancedLogic.NetworkModeFor("softbus", null) == "Softbus", "network mode: Softbus maps to Softbus");
            check(PlcSimAdvancedLogic.NetworkModeFor("TCPIP", "TCPIPSingleAdapter") == "TCPIPSingleAdapter", "network mode: TCPIP keeps the current TCPIP variant");
            check(PlcSimAdvancedLogic.NetworkModeFor("TCPIP", "Softbus") == "TCPIPMultipleAdapter" && PlcSimAdvancedLogic.NetworkModeFor("tcpip", "") == "TCPIPMultipleAdapter", "network mode: TCPIP from Softbus / unknown falls back to the multi-adapter mode");
            check(PlcSimAdvancedLogic.NetworkModeFor("tcpipsingleadapter", "Softbus") == "TCPIPSingleAdapter", "network mode: an ENetworkMode name is taken literally, case-insensitive");
            check(Fails(() => PlcSimAdvancedLogic.NetworkModeFor("None", "Softbus")) && Fails(() => PlcSimAdvancedLogic.NetworkModeFor("", "Softbus")), "[sentinel] None / empty cannot be mapped to a network mode");

            // ---- 2.7.54 operating mode names (PLCSIM Advanced 4+: SingleStep_C / _CT / _P / _CP / ...; "SingleStep" alone no longer exists)
            check(PlcSimAdvancedLogic.OperatingModeCandidates("singleStep").SequenceEqual(new[] { "SingleStep_C", "SingleStep_CP", "SingleStep" }), "operating mode: singleStep prefers the one-sync-point-per-cycle mode (SingleStep_C), then _CP, then the legacy name");
            check(PlcSimAdvancedLogic.SyncPointWaitMs >= 1000 && PlcSimAdvancedLogic.SyncPointPollMs >= 1, "operating mode: sync point wait budget is a real wait, not a spin");
            check(PlcSimAdvancedLogic.OperatingModeCandidates("default").SequenceEqual(new[] { "Default" }) && PlcSimAdvancedLogic.OperatingModeCandidates("TimespanSynchronized_CP").SequenceEqual(new[] { "TimespanSynchronized_CP" }), "operating mode: default and literal names pass through");

            // ---- value map / name list
            var map = PlcSimAdvancedLogic.ParseValueMap("{\"\\\"Start\\\"\": true, \"\\\"DB\\\".Speed\": 50}", "valuesJson");
            check(map.Count == 2 && map[0].Key == "\"Start\"" && map[1].Key == "\"DB\".Speed", "object form keeps quoted names");
            var arr = PlcSimAdvancedLogic.ParseValueMap("[{\"name\":\"\\\"A\\\"\",\"value\":1}]", "valuesJson");
            check(arr.Count == 1 && arr[0].Key == "\"A\"", "array form");
            check(Fails(() => PlcSimAdvancedLogic.ParseValueMap("{}", "v")) && Fails(() => PlcSimAdvancedLogic.ParseValueMap("[1]", "v")) && Fails(() => PlcSimAdvancedLogic.ParseValueMap("{\"\":1}", "v")), "[sentinel] empty/invalid maps refused");
            check(PlcSimAdvancedLogic.ParseNameList("\"A\", \"B\"", "n").SequenceEqual(new[] { "\"A\"", "\"B\"" }) && PlcSimAdvancedLogic.ParseNameList("[\"A\"]", "n").Count == 1 && PlcSimAdvancedLogic.ParseNameList("", "n").Count == 0, "name list forms");

            // ---- conversion
            check((bool)PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(true), "Bool") && (bool)PlcSimAdvancedLogic.ConvertValue(JsonValue.Create("1"), "Bool") && !(bool)PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(0), "Bool"), "Bool from bool/string/number");
            check(PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(-5), "Int16") is short s16 && s16 == -5, "Int16");
            check(PlcSimAdvancedLogic.ConvertValue(JsonValue.Create("16#FF"), "UInt8") is byte u8 && u8 == 255, "UInt8 from 16# hex");
            check(PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(3.5), "Float") is float f && Math.Abs(f - 3.5f) < 1e-6, "Float");
            check(PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(7.0), "Int32") is int i32 && i32 == 7, "integral double accepted for Int32");
            check(Fails(() => PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(300), "UInt8")), "[sentinel] UInt8 overflow refused");
            check(Fails(() => PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(1.5), "Int32")), "[sentinel] fractional value refused for Int32");
            check(Fails(() => PlcSimAdvancedLogic.ConvertValue(JsonValue.Create(1), "Struct")), "[sentinel] struct type refused");
            check(Fails(() => PlcSimAdvancedLogic.ConvertValue(new JsonObject(), "Int32")), "[sentinel] non-scalar refused");
            check(PlcSimAdvancedLogic.ConvertValue(JsonValue.Create("A"), "WChar") is char c && c == 'A', "WChar");

            // ---- comparison
            check(PlcSimAdvancedLogic.ValuesMatch(true, JsonValue.Create(true), 0) && PlcSimAdvancedLogic.ValuesMatch(true, JsonValue.Create(1), 0) && !PlcSimAdvancedLogic.ValuesMatch(false, JsonValue.Create(true), 0), "bool comparison");
            check(PlcSimAdvancedLogic.ValuesMatch(1.0005f, JsonValue.Create(1.0), 0.001) && !PlcSimAdvancedLogic.ValuesMatch(1.01f, JsonValue.Create(1.0), 0.001), "float tolerance");
            check(PlcSimAdvancedLogic.ValuesMatch((short)5, JsonValue.Create(5), 0) && PlcSimAdvancedLogic.ValuesMatch((short)5, JsonValue.Create(6), 1) && !PlcSimAdvancedLogic.ValuesMatch((short)5, JsonValue.Create(7), 1), "integer tolerance");
            check(PlcSimAdvancedLogic.ValuesMatch((ushort)561, JsonValue.Create("16#0231"), 0) &&
                PlcSimAdvancedLogic.ValuesMatch((ushort)561, JsonValue.Create("16#02_31"), 0), "hex literal for integer actual");
            check(!PlcSimAdvancedLogic.ValuesMatch((short)-1, JsonValue.Create("16#FFFF"), 0) &&
                PlcSimAdvancedLogic.ValuesMatch((short)5, JsonValue.Create("16#6"), 1), "hex literal range and tolerance");
            check(PlcSimAdvancedLogic.ValuesMatch(9007199254740993L, JsonValue.Create("9007199254740993.0"), 0) &&
                !PlcSimAdvancedLogic.ValuesMatch((short)5, JsonValue.Create("5.0000000001"), 0), "decimal text keeps decimal comparison");
            check(!PlcSimAdvancedLogic.ValuesMatch((ushort)561, JsonValue.Create("abc"), 0), "non-numeric text for integer actual");
            check(!PlcSimAdvancedLogic.ValuesMatch(null, JsonValue.Create(1), 0) && PlcSimAdvancedLogic.ValuesMatch(null, null, 0), "null handling");
            check(PlcSimAdvancedLogic.ToJson((ushort)9)!.ToString() == "9" && PlcSimAdvancedLogic.ToJson('x')!.ToString() == "x" && PlcSimAdvancedLogic.ToJson(null) == null, "ToJson");

            // ---- scenario
            var scenario = PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"PLC_1\",\"steps\":[{\"write\":{\"\\\"Start\\\"\":true}},{\"cycles\":5},{\"waitMs\":20},{\"assert\":{\"\\\"Run\\\"\":true},\"tolerance\":0.5,\"note\":\"n\"},{\"run\":true}]}");
            check(scenario.Instance == "PLC_1" && scenario.Mode == "singleStep" && scenario.StopOnFailure, "scenario defaults");
            check(scenario.Steps.Select(x => x.Kind).SequenceEqual(new[] { "write", "cycles", "wait", "assert", "run" }), "step kinds in order");
            check(scenario.Steps[3].Tolerance == 0.5 && scenario.Steps[3].Note == "n" && scenario.Steps[1].Count == 5, "step details");
            var plan = PlcSimAdvancedLogic.ScenarioPlan(scenario);
            check(plan["writes"]!.GetValue<int>() == 1 && plan["asserts"]!.GetValue<int>() == 1 && plan["cycles"]!.GetValue<int>() == 5 && plan["modeChanges"]!.AsArray().Count == 1, "scenario plan counts");
            check(Fails(() => PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\",\"steps\":[{\"write\":{\"a\":1},\"cycles\":2}]}")), "[sentinel] step with two kinds refused");
            check(Fails(() => PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\",\"steps\":[]}")), "[sentinel] empty steps refused");
            check(Fails(() => PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\",\"mode\":\"fast\",\"steps\":[{\"cycles\":1}]}")), "[sentinel] unknown mode refused");
            check(Fails(() => PlcSimAdvancedLogic.ParseScenario("{\"instance\":\"P\",\"steps\":[{\"cycles\":0}]}")), "[sentinel] cycles range enforced");

            // ---- channel without PLCSIM Advanced on this machine: clear failure, never a crash
            var probed = PlcSimAdvancedChannel.ProbePaths(null);
            check(probed.All(p => p.EndsWith(PlcSimAdvancedLogic.ApiFileName, StringComparison.OrdinalIgnoreCase)), "probe paths end with the API file name");
            try
            {
                PlcSimAdvancedChannel.Load(Path.Combine(Path.GetTempPath(), "no-plcsim-" + Guid.NewGuid().ToString("N")));
                check(true, "PLCSIM Advanced API present on this machine (skipping not-found assertion)");
            }
            catch (InvalidOperationException ex)
            {
                check(ex.Message.StartsWith("PLCSIM Advanced API (", StringComparison.Ordinal) && ex.Message.Contains("Probed:"), "missing API reports probe list" + (ex.Message.StartsWith("PLCSIM Advanced API (", StringComparison.Ordinal) && ex.Message.Contains("Probed:") ? "" : ": " + ex.Message.Substring(0, Math.Min(80, ex.Message.Length))));
            }
        }
    }
}
