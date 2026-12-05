using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.PlcWorker.Runtime;
using TiaMcpServer.Runtime;
using Xunit;

namespace TiaMcp.Engine.Tests
{
    public sealed class PlcSimScenarioRunnerTests
    {
        // Step through the production channel's reflection calls on this in-memory instance.
        private sealed class Target : IPlcSimScenarioTarget
        {
            public readonly List<string> Calls = new();
            public readonly Dictionary<string, object?> Written = new();
            public Func<string, int, object?> Value = (_, cycle) => cycle;
            public long NowMs { get; set; }
            public int Cycle { get; private set; }
            public int CycleMs = 2;
            public int SleepOverrunMs;
            public int WriteMs;
            public string OperatingState { get { Calls.Add("freeze"); return "Freeze"; } }
            public void RunToNextSyncPoint() { Calls.Add("next"); Cycle++; NowMs += CycleMs; }
            string IPlcSimScenarioTarget.OperatingState() { Calls.Add("state"); return "Freeze"; }
            public void Sleep(int ms) { Calls.Add("sleep " + ms); NowMs += ms + SleepOverrunMs; }
            public string? Lifecycle(string action, int timeoutMs) { Calls.Add(action + " " + timeoutMs); return "OK"; }
            public string WriteWithRefresh(string name, JsonNode? value)
            {
                Calls.Add("write " + name);
                Written[name] = (int?)value;
                NowMs += WriteMs;
                return "Int32";
            }
            private (string, object?) Sample(string name) => ("Int32", Written.TryGetValue(name, out var value) ? value : Value(name, Cycle));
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

        private sealed class ReadOnlyInstance(string name)
        {
            public static ReadOnlyInstance CreateInterface(string name) => new(name);
            public string Name => name;
            public string OperatingState => "Run";
            public void UpdateTagList() { }
            public BitValue Read(string tag) => new("Bool", tag == "Ready");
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
