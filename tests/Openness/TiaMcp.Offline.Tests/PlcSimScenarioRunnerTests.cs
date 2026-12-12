using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.PlcWorker.Runtime;
using Xunit;
using TiaMcp.Logic.Runtime;
using TiaMcp.OnlineChannels.Runtime;

namespace TiaMcp.Offline.Tests
{
    public sealed class PlcSimScenarioRunnerTests
    {
        // Step through the production channel's reflection calls on this in-memory instance.
        private sealed class Target : IPlcSimScenarioTarget
        {
            public readonly List<string> Calls = new();
            public readonly Dictionary<string, JsonNode?> Written = new();
            public readonly Dictionary<string, string> Types = new();
            public Action<Target>? Program;
            public string? FailingWrite;
            public Func<string, int, object?> Value = (_, cycle) => cycle;
            public long NowMs { get; set; }
            public int Cycle { get; private set; }
            public int CycleMs = 2;
            public int SleepOverrunMs;
            public int WriteMs;
            public string OperatingState { get { Calls.Add("freeze"); return "Freeze"; } }
            public void RunToNextSyncPoint() { Calls.Add("next"); Cycle++; NowMs += CycleMs; Program?.Invoke(this); }
            string IPlcSimScenarioTarget.OperatingState() { Calls.Add("state"); return "Freeze"; }
            public void Sleep(int ms) { Calls.Add("sleep " + ms); NowMs += ms + SleepOverrunMs; }
            public string? Lifecycle(string action, int timeoutMs) { Calls.Add(action + " " + timeoutMs); return "OK"; }
            public string WriteWithRefresh(string name, JsonNode? value)
            {
                Calls.Add("write " + name);
                Written[name] = value?.DeepClone();
                NowMs += WriteMs;
                return TagType(name);
            }
            public void Write(string name, string type, JsonNode? value)
            {
                Calls.Add("model write " + name);
                if (name == FailingWrite) throw new InvalidOperationException("fixture write failed");
                Written[name] = value?.DeepClone();
                NowMs += WriteMs;
            }
            private string TagType(string name) => Types.TryGetValue(name, out var type) ? type : "Int32";
            private (string, object?) Sample(string name) => (TagType(name),
                Written.TryGetValue(name, out var value) ? PlcSimAdvancedLogic.ConvertValue(value, TagType(name)) : Value(name, Cycle));
            public (string, object?) ReadWithRefresh(string name) { Calls.Add("check " + name); return Sample(name); }
            public (string, object?) Read(string name) { Calls.Add("trace " + name); return Sample(name); }
            public (int steps, long waitedMs, string finalState, string? failure) StepCycles(int count, Func<int, bool> atFreeze)
            {
                Calls.Add("step " + count);
                return PlcSimAdvancedChannel.StepCycles(this, count, PlcSimAdvancedLogic.SyncPointWaitMs, PlcSimAdvancedLogic.SyncPointPollMs, atFreeze);
            }
        }

        private static PlcSimScenarioRunner Run(Target target, string steps, string fields = "", long start = 0)
        {
            string json = """{"instance":"P","steps":[""" + steps + "]" + fields + "}";
            return PlcSimScenarioRunner.Run(PlcSimAdvancedLogic.ParseScenario(json), target, start);
        }

        [Fact]
        public void Existing_steps_keep_their_call_order_and_one_batch_for_cycles()
        {
            var target = new Target();
            var result = Run(target, """
                {"write":{"A":4}},{"cycles":2},{"waitMs":15},{"assert":{"A":4}},{"powerOn":true},{"run":true},{"stop":true}
                """);
            Assert.Equal(new[] { "write A", "state", "step 2", "freeze", "next", "freeze", "next", "freeze", "state", "sleep 15", "state",
                "check A", "state", "powerOn 120000", "state", "run 60000", "state", "stop 60000", "state" }, target.Calls);
            Assert.Null(result.Trace);
            Assert.Equal("OK", (string?)result.Steps[4]!["runtimeErrorCode"]);
            Assert.Equal(7, result.Steps.Count);
            Assert.Equal(1, result.AssertionsPassed);
            Assert.True(result.DataComplete && result.MayHaveChanged);
        }

        [Fact]
        public void Trace_captures_one_cycle_pulses_and_progression_in_order()
        {
            var target = new Target { Value = (name, cycle) => name == "pulse" ? (cycle == 2 ? 1 : 0) : new[] { 0, 10, 20, 99 }[cycle] };
            var result = Run(target, """{"cycles":3}""", ""","traceTags":["pulse","step"]""");
            var expected = JsonNode.Parse("""
                {"tags":["pulse","step"],"events":[
                 {"cycle":1,"step":1,"changes":[{"name":"step","before":0,"after":10}]},
                 {"cycle":2,"step":1,"changes":[{"name":"pulse","before":0,"after":1},{"name":"step","before":10,"after":20}]},
                 {"cycle":3,"step":1,"changes":[{"name":"pulse","before":1,"after":0},{"name":"step","before":20,"after":99}]}],
                 "truncated":false,"readErrors":[]}
                """);
            Assert.True(JsonNode.DeepEquals(expected, result.Trace), result.Trace!.ToJsonString());
            Assert.Equal(8, target.Calls.Count(call => call.StartsWith("trace ", StringComparison.Ordinal)));
            Assert.Equal(0, result.FailedSteps);
        }

        [Fact]
        public void Writes_between_batches_are_visible_at_the_next_cycle_and_failed_tags_are_dropped_once()
        {
            var target = new Target { Value = (name, _) => name == "missing" ? throw new InvalidOperationException("not found") : 0 };
            var result = Run(target, """{"cycles":1},{"write":{"A":5}},{"waitUntil":{"A":5}},{"cycles":1}""", ""","traceTags":["A","missing"]""");
            var trace = result.Trace!;
            Assert.Equal("""[{"cycle":2,"step":4,"changes":[{"name":"A","before":0,"after":5}]}]""", trace["events"]!.ToJsonString());
            Assert.Equal("""[{"name":"missing","message":"not found"}]""", trace["readErrors"]!.ToJsonString());
            Assert.Equal(1, target.Calls.Count(call => call == "trace missing"));
            Assert.Equal(3, target.Calls.Count(call => call == "trace A"));
            Assert.Equal(0, result.FailedSteps);
        }

        [Theory, InlineData(0, true), InlineData(2, true), InlineData(3, false)]
        public void WaitUntil_checks_the_initial_and_final_freezes_and_counts_as_an_assertion(int expected, bool satisfied)
        {
            var target = new Target();
            var result = Run(target, $$"""{"waitUntil":{"A":{{expected}},"B":{{expected}}},"maxCycles":2,"note":"both"},{"waitMs":10}""",
                ""","traceTags":["A"]""");
            int cycles = Math.Min(expected, 2);
            var row = result.Steps[0]!;
            Assert.Equal(satisfied, (bool?)row["satisfied"]);
            Assert.Equal(cycles, (int?)row["cyclesStepped"]);
            Assert.Equal(2, row["checks"]!.AsArray().Count);
            Assert.Equal(cycles, (int?)row["checks"]![1]!["actual"]);
            Assert.Equal("both", (string?)row["note"]);
            Assert.Equal(satisfied ? 1 : 0, result.AssertionsPassed);
            Assert.Equal(satisfied ? 0 : 1, result.FailedSteps);
            Assert.Equal(satisfied ? 2 : 1, result.Steps.Count);
            Assert.Equal(cycles, result.Trace!["events"]!.AsArray().Count);
            Assert.Equal(cycles + 1, target.Calls.Count(call => call == "trace A"));
            Assert.True(result.MayHaveChanged);
            Assert.False(result.OutcomeUnknown);
        }

        [Theory, InlineData(1, true), InlineData(3, false)]
        public void Trace_truncates_only_when_an_additional_change_event_is_omitted(int limit, bool truncated)
        {
            var target = new Target();
            var result = Run(target, """{"cycles":3}""", ",\"traceTags\":[\"A\"],\"maxTraceEvents\":" + limit);
            Assert.Equal(limit, result.Trace!["events"]!.AsArray().Count);
            Assert.Equal(truncated, (bool?)result.Trace["truncated"]);
            Assert.Equal(4, target.Calls.Count(call => call == "trace A"));
            Assert.Equal(0, result.FailedSteps);
        }

        [Theory, InlineData(true), InlineData(false)]
        public void Default_waitUntil_checks_all_values_and_clips_the_last_poll(bool reachesValue)
        {
            var target = new Target();
            target.Value = (name, _) => name == "A" ? 1 : reachesValue && target.NowMs == 25 ? 2 : 0;
            var result = Run(target, """{"waitUntil":{"A":1,"B":2.01},"tolerance":0.02,"timeoutMs":25,"pollMs":10}""", ""","mode":"default" """);
            var row = result.Steps[0]!;
            Assert.Equal(25, (long?)row["waitedMs"]);
            Assert.Equal(reachesValue, (bool?)row["satisfied"]);
            Assert.Equal(reachesValue, (bool?)row["checks"]![1]!["ok"]);
            Assert.Equal(reachesValue ? 1 : 0, result.AssertionsPassed);
            Assert.Equal(reachesValue ? 0 : 1, result.FailedSteps);
            Assert.Equal(new[] { "sleep 10", "sleep 10", "sleep 5" }, target.Calls.Where(call => call.StartsWith("sleep ", StringComparison.Ordinal)));
            Assert.False(result.MayHaveChanged || result.OutcomeUnknown);
        }

        [Theory, InlineData("singleStep", true), InlineData("default", false)]
        public void WaitUntil_read_exceptions_follow_the_effects_of_the_mode(string mode, bool unknown)
        {
            var target = new Target { Value = (_, _) => throw new InvalidOperationException("read failed") };
            var result = Run(target, """{"waitUntil":{"A":2}},{"waitMs":1}""", ",\"stopOnFailure\":false,\"mode\":\"" + mode + "\"");
            Assert.Equal(unknown, result.OutcomeUnknown);
            Assert.Equal(unknown, (bool?)result.Steps[0]!["outcomeUnknown"] ?? false);
            Assert.Equal(unknown ? 1 : 2, result.Steps.Count);
            Assert.Equal(1, result.FailedSteps);
        }

        [Fact]
        public void Default_waitUntil_checks_once_more_when_the_final_sleep_overshoots()
        {
            var target = new Target { SleepOverrunMs = 1 };
            target.Value = (_, _) => target.NowMs >= 26 ? 1 : 0;
            var result = Run(target, """{"waitUntil":{"A":1},"timeoutMs":25,"pollMs":10}""", ""","mode":"default" """);
            var row = Assert.Single(result.Steps)!;
            Assert.Equal(new[] { "check A", "sleep 10", "check A", "sleep 10", "check A", "sleep 3", "check A", "state" }, target.Calls);
            Assert.Equal(26, (long?)row["waitedMs"]);
            Assert.True((bool?)row["satisfied"]);
            Assert.True((bool?)row["ok"]);
            Assert.True(result.Passed);
        }

        [Fact]
        public void Final_write_completes_exactly_at_the_budget_boundary()
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 2, WriteMs = 2 };
            var result = Run(target, """{"write":{"A":4}}""");
            Assert.True((bool?)Assert.Single(result.Steps)!["ok"]);
            Assert.Equal(PlcSimAdvancedLogic.ScenarioBudgetMs, target.NowMs);
            Assert.False(result.BudgetExceeded);
            Assert.True(result.Passed);
            Assert.True(result.DataComplete);
        }

        [Fact]
        public void Assert_accepts_hex_literals_for_integer_tags()
        {
            const string tag = "\"Drv\".ZSW1";
            string key = "\"\\\"Drv\\\".ZSW1\"";
            var target = new Target { Value = (_, _) => (ushort)0x0231 };
            target.Types[tag] = "UInt16";
            var result = Run(target, "{\"assert\":{" + key + ":\"16#0231\"}}");
            Assert.True((bool?)result.Steps[0]!["ok"]);
            Assert.True((bool?)result.Steps[0]!["checks"]![0]!["ok"]);
            var wrong = Run(target, "{\"assert\":{" + key + ":\"16#0232\"}}");
            Assert.False((bool?)wrong.Steps[0]!["checks"]![0]!["ok"]);
        }

        [Fact]
        public void WaitUntil_accepts_hex_literals_and_stops_before_max_cycles()
        {
            const string tag = "\"Drv\".ZSW1";
            string key = "\"\\\"Drv\\\".ZSW1\"";
            var target = new Target { Value = (_, cycle) => (ushort)(cycle >= 3 ? 0x0231 : 0) };
            target.Types[tag] = "UInt16";
            var result = Run(target, "{\"waitUntil\":{" + key + ":\"16#0231\"},\"maxCycles\":10}");
            var row = result.Steps[0]!;
            Assert.True((bool?)row["satisfied"]);
            Assert.Equal(3, (int?)row["cyclesStepped"]);
        }

        [Fact]
        public void Written_hex_literal_matches_the_same_literal_in_lower_case()
        {
            const string tag = "\"Drv\".STW1";
            string key = "\"\\\"Drv\\\".STW1\"";
            var target = new Target();
            target.Types[tag] = "UInt16";
            var result = Run(target, "{\"write\":{" + key + ":\"16#047E\"}},{\"assert\":{" + key + ":\"16#047e\"}}");
            Assert.True(result.Passed);
            Assert.Equal(1, result.AssertionsPassed);
        }

        [Fact]
        public void Final_fault_reports_drive_status_without_another_cycle()
        {
            var target = new Target();
            target.Types["control"] = target.Types["status"] = "UInt16";
            var result = Run(target, """
                {"write":{"control":1150}},{"cycles":1},{"fault":{"component":"drive","mode":"fault"}}
                """, ""","plantModel":{"cycleMs":10,"components":[{"id":"drive","kind":"profidrive","stw1":"control","zsw1":"status","rampMs":100}]}""");
            Assert.True(result.Passed);
            var state = result.PlantModel!["components"]![0]!["state"]!;
            Assert.Equal("fault", (string?)state["state"]);
            Assert.Equal(0x278, (int?)state["zsw1"]);
        }

        [Fact]
        public void Final_poll_can_match_after_a_budget_clipped_sleep()
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 3 };
            target.Value = (_, _) => target.NowMs == PlcSimAdvancedLogic.ScenarioBudgetMs ? 1 : 0;
            var result = Run(target, """{"waitUntil":{"A":1}},{"write":{"later":5}}""", ""","mode":"default" """);
            var row = Assert.Single(result.Steps)!;
            Assert.Equal(new[] { "check A", "sleep 3", "check A", "state" }, target.Calls);
            Assert.True((bool?)row["satisfied"]);
            Assert.True((bool?)row["ok"]);
            Assert.Null(row["error"]);
            Assert.Equal(1, result.AssertionsPassed);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.DataComplete);
        }

        [Fact]
        public void Completed_write_keeps_its_success_when_it_uses_the_remaining_budget()
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 2, WriteMs = 3 };
            var result = Run(target, """{"write":{"A":4}},{"write":{"later":5}}""", ""","mode":"default","stopOnFailure":false""");
            var row = Assert.Single(result.Steps)!;
            Assert.True((bool?)row["ok"]);
            Assert.Null(row["error"]);
            Assert.Equal(4, (int?)Assert.Single(row["written"]!.AsArray())!["value"]);
            Assert.False(target.Written.ContainsKey("later"));
            Assert.Equal(0, result.FailedSteps);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.Passed || result.DataComplete || result.OutcomeUnknown);
        }

        [Theory, InlineData("assert"), InlineData("waitUntil")]
        public void Failed_read_keeps_its_diagnostic_when_it_uses_the_remaining_budget(string kind)
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 1 };
            target.Value = (_, _) => { target.NowMs++; throw new InvalidOperationException("fixture read failed"); };
            var result = Run(target, "{\"" + kind + "\":{\"A\":1}},{\"write\":{\"later\":5}}", ""","mode":"default","stopOnFailure":false""");
            var row = Assert.Single(result.Steps)!;
            Assert.Equal("fixture read failed", (string?)row["error"]);
            Assert.False((bool?)row["ok"]);
            Assert.Equal(1, result.FailedSteps);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.DataComplete || result.OutcomeUnknown);
            Assert.Empty(target.Written);
        }

        [Theory, InlineData(true), InlineData(false)]
        public void Final_freeze_check_keeps_its_verdict_at_the_scenario_deadline(bool matches)
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 3 };
            target.Value = (_, cycle) =>
            {
                if (cycle == 1) target.NowMs++;
                return cycle == 1 && matches ? 1 : 0;
            };
            var result = Run(target, """{"waitUntil":{"A":1},"maxCycles":1},{"waitMs":1}""");
            var row = Assert.Single(result.Steps)!;
            Assert.Equal(matches, (bool?)row["satisfied"]);
            Assert.Equal(matches, (bool?)row["ok"]);
            Assert.Null(row["error"]);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.DataComplete);
        }

        [Theory, InlineData(4, true), InlineData(5, false)]
        public void Wait_at_the_deadline_fails_only_if_its_requested_sleep_was_cut_short(int requested, bool completed)
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 4 };
            var result = Run(target, "{\"waitMs\":" + requested + "},{\"waitMs\":1}");
            var row = Assert.Single(result.Steps)!;
            Assert.Equal(completed, (bool?)row["ok"]);
            Assert.Equal(completed ? null : "scenario time budget exceeded", (string?)row["error"]);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.DataComplete);
        }

        [Theory]
        [InlineData("""{"cycles":10}""", "singleStep")]
        [InlineData("""{"waitUntil":{"A":20},"maxCycles":10}""", "singleStep")]
        [InlineData("""{"waitUntil":{"A":20}}""", "default")]
        [InlineData("""{"waitMs":20}""", "default")]
        public void Scenario_budget_includes_setup_and_stops_at_the_current_step(string step, string mode)
        {
            var target = new Target { NowMs = 100 + PlcSimAdvancedLogic.ScenarioBudgetMs - 4 };
            var result = Run(target, step + """,{"write":{"later":1}}""", ",\"stopOnFailure\":false,\"mode\":\"" + mode + "\"", start: 100);
            var row = Assert.Single(result.Steps)!;
            Assert.Equal(100 + PlcSimAdvancedLogic.ScenarioBudgetMs, target.NowMs);
            Assert.Equal("scenario time budget exceeded", (string?)row["error"]);
            Assert.False((bool?)row["ok"]);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.DataComplete || result.OutcomeUnknown);
            Assert.Equal(0, result.AssertionsPassed);
            Assert.Equal(1, result.FailedSteps);
            Assert.Empty(target.Written);
            if (mode == "singleStep") Assert.Equal(2, (int?)row["cyclesStepped"]);
            else Assert.Contains("sleep 4", target.Calls);
        }

        [Fact]
        public void Expiry_on_the_only_step_leaves_data_incomplete_and_never_advances()
        {
            var target = new Target { NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs };
            var result = Run(target, """{"cycles":1}""");
            Assert.Single(result.Steps);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.DataComplete || result.MayHaveChanged || result.OutcomeUnknown);
            Assert.Empty(target.Calls);
        }

        private sealed record BitValue(string Type, bool Bool);

        private const string CylinderModel = """
            ,"plantModel":{"cycleMs":10,"components":[{"id":"lift","kind":"cylinder","extend":"extend","extendedSensor":"up",
            "retractedSensor":"down","travelMs":25}]}
            """;

        private static Target CylinderTarget()
        {
            var target = new Target { Value = (_, _) => false };
            foreach (string name in new[] { "extend", "up", "down", "done" }) target.Types[name] = "Bool";
            target.Program = t =>
            {
                t.Written["extend"] = true;
                t.Written["done"] = (bool?)t.Written["up"] == true;
            };
            return target;
        }

        [Theory, InlineData(false), InlineData(true)]
        public void Closed_loop_wait_reads_the_new_sensor_and_the_program_uses_it_on_the_next_cycle(bool jammed)
        {
            var target = CylinderTarget();
            string steps = (jammed ? """{"fault":{"component":"lift","mode":"jammed"}},""" : "")
                + """{"waitUntil":{"up":true},"maxCycles":3},{"waitUntil":{"done":true},"maxCycles":1}""";
            var result = Run(target, steps, CylinderModel + ""","traceTags":["up"]""");
            Assert.Equal(!jammed, result.Passed);
            Assert.False(result.OutcomeUnknown || result.BudgetExceeded);
            Assert.Equal(jammed ? 0 : 2, result.AssertionsPassed);
            Assert.Equal(jammed ? 3 : 4, target.Cycle);
            Assert.Equal(3, (int?)result.Steps[jammed ? 1 : 0]!["cyclesStepped"]);
            Assert.Equal(jammed ? 1 : 2, target.Calls.Count(c => c == "model write up"));
            Assert.Equal(jammed ? 1 : 2, target.Calls.Count(c => c == "model write down"));
            var state = result.PlantModel!["components"]![0]!;
            Assert.Equal("lift", (string?)state["id"]);
            Assert.Equal("cylinder", (string?)state["kind"]);
            Assert.Equal(jammed ? "jammed" : "none", (string?)state["fault"]);
            Assert.Equal(jammed ? 0 : 25, (int?)state["state"]!["positionMs"]);
            if (jammed) Assert.Empty(result.Trace!["events"]!.AsArray());
            else
            {
                var change = Assert.Single(result.Trace!["events"]!.AsArray())!;
                Assert.Equal(3, (int?)change["cycle"]);
                Assert.True((bool?)change["changes"]![0]!["after"]);
            }
        }

        [Fact]
        public void Plain_write_can_override_a_model_output_until_the_model_changes_it()
        {
            var target = CylinderTarget();
            target.Program = t => t.Written["extend"] = t.Cycle >= 3;
            var result = Run(target, """
                {"cycles":1},{"write":{"up":true}},{"cycles":1},{"assert":{"up":true}},{"cycles":3}
                """, CylinderModel);
            Assert.True(result.Passed);
            Assert.Equal(2, target.Calls.Count(c => c == "model write up"));
            Assert.Equal(6, target.Calls.Count(c => c == "trace extend"));
            Assert.Equal(1, target.Calls.Count(c => c == "trace up"));
        }

        [Fact]
        public void Fault_only_steps_observe_operating_state_without_tag_io_or_effect_flags()
        {
            var target = CylinderTarget();
            var result = Run(target, """{"fault":{"component":"lift","mode":"jammed"}}""", CylinderModel);
            Assert.Equal(new[] { "state" }, target.Calls);
            Assert.False(result.MayHaveChanged || result.OutcomeUnknown);
        }

        [Theory, InlineData("read", "extend"), InlineData("type", "up"), InlineData("write", "down")]
        public void Model_failures_name_the_tag_and_stop_even_if_stop_on_failure_is_false(string reason, string tag)
        {
            var target = CylinderTarget();
            if (reason == "read") target.Value = (name, _) => name == tag ? throw new InvalidOperationException("fixture read failed") : false;
            if (reason == "type") target.Types[tag] = "Int32";
            if (reason == "write") target.FailingWrite = tag;
            var result = Run(target, """{"waitUntil":{"up":true}},{"cycles":1}""", CylinderModel + ""","stopOnFailure":false""");
            var row = Assert.Single(result.Steps)!;
            Assert.Contains("'" + tag + "'", (string?)row["error"]);
            Assert.True(result.OutcomeUnknown && result.MayHaveChanged);
            Assert.False(result.BudgetExceeded || result.Passed);
            Assert.Equal(0, target.Cycle);
        }

        [Fact]
        public void Model_writes_observe_the_wall_budget_at_freeze()
        {
            var target = CylinderTarget();
            target.NowMs = PlcSimAdvancedLogic.ScenarioBudgetMs - 1;
            target.WriteMs = 1;
            var result = Run(target, """{"cycles":1}""", CylinderModel);
            Assert.True(result.BudgetExceeded);
            Assert.False(result.OutcomeUnknown || result.DataComplete);
            Assert.Contains("model write up", target.Calls);
            Assert.DoesNotContain("model write down", target.Calls);
            Assert.Equal(0, target.Cycle);
        }

        [Fact]
        public void A_changed_input_type_after_initialization_stops_at_the_named_tag()
        {
            var target = CylinderTarget();
            target.Program = t => t.Types["extend"] = "Int32";
            var result = Run(target, """{"cycles":3}""", CylinderModel);
            var row = Assert.Single(result.Steps)!;
            Assert.Contains("'extend'", (string?)row["error"]);
            Assert.True(result.OutcomeUnknown);
            Assert.False(result.BudgetExceeded);
            Assert.Equal(1, target.Cycle);
        }

        [Theory, InlineData(true, true), InlineData(false, false)]
        public void Model_preview_declares_writes_and_never_loads_a_target(bool dryRun, bool confirm)
        {
            int loads = 0;
            var adapter = new PlcSimAdvancedAdapter(_ => { loads++; throw new InvalidOperationException(); });
            var json = """{"instance":"P","steps":[{"fault":{"component":"lift","mode":"jammed"}},{"cycles":5}]""" + CylinderModel + "}";
            var report = adapter.RunPlcSimAdvancedTestScenario(json, confirm, dryRun);
            Assert.True(report.Ok, report.Message);
            Assert.Equal(0, loads);
            Assert.False((bool?)report.Data!["executed"]);
            Assert.True((bool?)report.Data["safety"]!["writesValues"]);
            var plan = report.Data["plan"]!;
            Assert.Equal(1, (int?)plan["faults"]);
            Assert.Equal(1, (int?)plan["plantModel"]!["components"]);
            Assert.Equal(3, (int?)plan["plantModel"]!["boundTags"]);
            Assert.Equal(15, (long?)plan["tracedReadBound"]);
        }

        private sealed class ReadOnlyInstance(string name)
        {
            public static ReadOnlyInstance CreateInterface(string name) => new(name);
            public string Name => name;
            public string OperatingState => "Run";
            public void UpdateTagList() { }
            public BitValue Read(string tag) => new("Bool", tag == "Ready");
        }

        private enum PrimitiveDataType { Bool }

        private struct DataValue
        {
            public PrimitiveDataType Type { get; set; }
            public bool Bool { get; set; }
        }

        private sealed class CountingInstance
        {
            public static CountingInstance CreateInterface(string name) => new();
            public string OperatingState => "Freeze";
            public Siemens.Simatic.Simulation.Runtime.EOperatingMode OperatingMode { get; set; }
            public void UpdateTagList() { }
            private bool command;
            private bool feedback = true;
            public int Reads { get; private set; }
            public List<bool> Writes { get; } = new();
            public void RunToNextSyncPoint() => command = !command;
            public DataValue Read(string tag)
            {
                Reads++;
                return new DataValue { Type = PrimitiveDataType.Bool, Bool = tag switch
                {
                    "cmd" => command, "fb" => feedback, _ => throw new ArgumentException(tag)
                } };
            }
            public void Write(string tag, DataValue value)
            {
                if (tag != "fb") throw new ArgumentException(tag);
                feedback = value.Bool;
                Writes.Add(feedback);
            }
        }

        [Fact]
        public void Feedback_writes_use_the_type_read_at_the_initial_freeze()
        {
            const string name = "CountingScenarioFixture";
            var api = new PlcSimApi { Assembly = typeof(CountingInstance).Assembly, Manager = typeof(CountingInstance),
                DataValue = typeof(DataValue), PrimitiveDataType = typeof(PrimitiveDataType) };
            var adapter = new PlcSimAdvancedAdapter(_ => api);
            string scenario = $$$"""
                {"instance":"{{{name}}}","steps":[{"cycles":3}],"plantModel":{"cycleMs":10,
                 "components":[{"id":"m","kind":"feedback","command":"cmd","feedback":"fb"}]}}
                """;
            try
            {
                var instance = (CountingInstance)PlcSimAdvancedChannel.Acquire(api, name);
                var report = adapter.RunPlcSimAdvancedTestScenario(scenario, confirmRun: true, dryRun: false);
                Assert.True(report.Ok, report.Data?.ToJsonString() ?? report.Message);
                Assert.Equal(new[] { false, true, false, true }, instance.Writes);
                Assert.Equal(2 + 3, instance.Reads); // Two bound tags at initialization, then one input per cycle.
            }
            finally { PlcSimAdvancedChannel.Forget(name); }
        }

        [Theory, InlineData(true), InlineData(false)]
        public void Executed_default_mode_scenario_reports_may_have_changed_even_for_read_only_steps(bool expected)
        {
            const string name = "ReadOnlyScenarioFixture";
            var api = new PlcSimApi { Assembly = typeof(ReadOnlyInstance).Assembly, Manager = typeof(ReadOnlyInstance), DataValue = typeof(BitValue) };
            var adapter = new PlcSimAdvancedAdapter(_ => api);
            var scenario = new JsonObject { ["instance"] = name, ["mode"] = "default",
                ["steps"] = new JsonArray(new JsonObject { ["assert"] = new JsonObject { ["Ready"] = expected } }) };
            try
            {
                var report = adapter.RunPlcSimAdvancedTestScenario(scenario.ToJsonString(), confirmRun: true, dryRun: false);
                Assert.True((bool?)report.Data!["executed"], report.Message);
                Assert.True((bool?)report.Data["steps"]![0]!["checks"]![0]!["actual"]);
                Assert.Equal(expected, report.Ok);
                Assert.True((bool?)report.Meta!["mayHaveChanged"]);
            }
            finally { PlcSimAdvancedChannel.Forget(name); }
        }

        [Theory, InlineData(true, true), InlineData(false, false)]
        public void Preview_or_missing_confirmation_validates_the_plan_without_loading_a_target(bool dryRun, bool confirm)
        {
            int loads = 0;
            var adapter = new PlcSimAdvancedAdapter(_ => { loads++; throw new InvalidOperationException(); });
            var report = adapter.RunPlcSimAdvancedTestScenario("""{"instance":"P","traceTags":["A"],"steps":[{"waitUntil":{"A":3}}]}""", confirm, dryRun);
            Assert.True(report.Ok);
            Assert.False((bool?)report.Data!["executed"]);
            Assert.Equal(1000, (long?)report.Data["plan"]!["tracedReadBound"]);
            Assert.True((bool?)report.Data["safety"]!["changesInstanceState"]);
            Assert.Equal(0, loads);
        }
    }
}

namespace Siemens.Simatic.Simulation.Runtime
{
    // The channel looks up this enum by its fully qualified SDK name.
    internal enum EOperatingMode { Default, SingleStep_C }
}
