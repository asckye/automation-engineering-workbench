using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static TiaMcp.Logic.Runtime.PlcSimAdvancedLogic;

namespace TiaMcp.Logic.Runtime
{
#if TIA_PLCSIM_COMPONENT
    internal
#else
    public
#endif
    interface IPlcSimScenarioTarget
    {
        public long NowMs { get; }
        public void Sleep(int ms);
        public string OperatingState();
        public string? Lifecycle(string action, int timeoutMs);
        public string WriteWithRefresh(string name, JsonNode? value);
        public (string type, object? value) ReadWithRefresh(string name);
        public (string type, object? value) Read(string name);
        public void Write(string name, string type, JsonNode? value);
        public (int steps, long waitedMs, string finalState, string? failure) StepCycles(int count, Func<int, bool> atFreeze);
    }

#if TIA_PLCSIM_COMPONENT
    internal
#else
    public
#endif
    sealed class PlcSimScenarioRunner
    {
        private readonly IPlcSimScenarioTarget target;
        private readonly Scenario scenario;
        private readonly long deadline;
        private readonly CycleTrace? trace;
        private readonly PlcPlantModel? plant;
        private readonly Dictionary<string, (string type, object? value)> samples = new Dictionary<string, (string, object?)>(StringComparer.Ordinal);
        private int cyclesStepped;
        public JsonArray Steps { get; } = new JsonArray();
        public JsonObject? Trace => trace?.Data;
        public JsonObject? PlantModel => plant?.Data;
        public int AssertionsPassed { get; private set; }
        public int FailedSteps { get; private set; }
        public bool MayHaveChanged { get; private set; }
        public bool OutcomeUnknown { get; private set; }
        public bool BudgetExceeded { get; private set; }
        public bool DataComplete => !BudgetExceeded && Steps.Count == scenario.Steps.Count;
        public bool Passed => !BudgetExceeded && FailedSteps == 0;

        private PlcSimScenarioRunner(Scenario scenario, IPlcSimScenarioTarget target, long startedMs)
        {
            this.scenario = scenario;
            this.target = target;
            deadline = startedMs + ScenarioBudgetMs;
            if (scenario.TraceTags.Count > 0) trace = new CycleTrace(scenario, target);
            plant = scenario.PlantModel?.Create();
        }

        public static PlcSimScenarioRunner Run(Scenario scenario, IPlcSimScenarioTarget target, long startedMs)
        {
            var runner = new PlcSimScenarioRunner(scenario, target, startedMs);
            foreach (var step in scenario.Steps)
            {
                bool ok = runner.RunStep(step);
                if (runner.BudgetExceeded || runner.OutcomeUnknown || !ok && scenario.StopOnFailure) break;
            }
            return runner;
        }

        private int RemainingMs => (int)Math.Max(0L, deadline - target.NowMs);

        private bool Fail(JsonObject row, string reason)
        {
            row["error"] = reason;
            BudgetExceeded |= reason == ScenarioBudgetFailure;
            return false;
        }

        private bool RunStep(ScenarioStep step)
        {
            var row = new JsonObject { ["index"] = step.Index, ["kind"] = step.Kind };
            if (step.Note.Length > 0) row["note"] = step.Note;
            bool assertion = step.Kind == "assert" || step.Kind == "waitUntil";
            bool changes = !assertion && step.Kind != "wait" && step.Kind != "fault" || step.Kind == "waitUntil" && scenario.Mode == "singleStep";
            bool ok;
            try
            {
                if (RemainingMs == 0) ok = Fail(row, ScenarioBudgetFailure);
                else
                {
                    MayHaveChanged |= changes;
                    ok = Execute(step, row);
                    row["state"] = target.OperatingState();
                }
            }
            catch (Exception ex)
            {
                ok = false;
                row["error"] = ex.Message;
                if (changes) { row["outcomeUnknown"] = true; OutcomeUnknown = true; }
            }
            row["ok"] = ok;
            Steps.Add(row);
            BudgetExceeded |= Steps.Count < scenario.Steps.Count && RemainingMs == 0;
            if (!ok) FailedSteps++;
            else if (assertion) AssertionsPassed++;
            return ok;
        }

        private bool Execute(ScenarioStep step, JsonObject row)
        {
            switch (step.Kind)
            {
                case "write":
                    var written = new JsonArray();
                    row["written"] = written;
                    foreach (var pair in step.Values)
                    {
                        var type = target.WriteWithRefresh(pair.Key, pair.Value);
                        written.Add(new JsonObject { ["name"] = pair.Key, ["type"] = type, ["value"] = pair.Value?.DeepClone() });
                    }
                    break;
                case "cycles":
                    var result = target.StepCycles(step.Count, cycle => AtFreeze(step.Index, cycle));
                    row["cyclesStepped"] = result.steps;
                    row["waitedMs"] = result.waitedMs;
                    row["stateAfterSteps"] = result.finalState;
                    row["cycles"] = step.Count;
                    if (result.failure != null) return Fail(row, result.failure);
                    break;
                case "wait":
                    int sleepMs = Math.Min(RemainingMs, step.Count);
                    target.Sleep(sleepMs);
                    row["waitMs"] = step.Count;
                    if (sleepMs < step.Count) return Fail(row, ScenarioBudgetFailure);
                    break;
                case "assert": return Check(step, row);
                case "fault":
                    plant!.SetFault(step.FaultComponent, step.FaultMode);
                    row["component"] = step.FaultComponent;
                    row["mode"] = step.FaultMode;
                    break;
                case "waitUntil": return scenario.Mode == "singleStep" ? WaitAtFreeze(step, row) : Poll(step, row);
                case "powerOn": row["runtimeErrorCode"] = target.Lifecycle("powerOn", 120000); break;
                case "run": case "stop": target.Lifecycle(step.Kind, 60000); break;
            }
            return true;
        }

        private bool AtFreeze(int stepIndex, int localCycle)
        {
            if (localCycle > 0) cyclesStepped++;
            if (RemainingMs == 0) return false;
            trace?.Sample(stepIndex, cyclesStepped, localCycle == 0);
            if (plant != null && (!plant.Initialized || localCycle > 0))
            {
                foreach (string tag in plant.TagsToRead)
                {
                    if (RemainingMs == 0) return false;
                    try
                    {
                        var sample = target.Read(tag);
                        if (plant.Initialized && sample.type != samples[tag].type)
                            throw new InvalidOperationException("Expected " + samples[tag].type + ", read " + sample.type + ".");
                        if (sample.value == null) throw new InvalidOperationException("No value for type " + sample.type + ".");
                        samples[tag] = sample;
                    }
                    catch (Exception ex) { throw new InvalidOperationException("Model read failed for tag '" + tag + "': " + ex.Message, ex); }
                }
                if (RemainingMs == 0) return false;
                foreach (var write in plant.Advance(samples))
                {
                    if (RemainingMs == 0) return false;
                    try { target.Write(write.Key, samples[write.Key].type, ToJson(write.Value)); }
                    catch (Exception ex) { throw new InvalidOperationException("Model write failed for tag '" + write.Key + "': " + ex.Message, ex); }
                    trace?.Observe(stepIndex, cyclesStepped, write.Key, write.Value);
                }
            }
            return RemainingMs > 0;
        }

        private bool WaitAtFreeze(ScenarioStep step, JsonObject row)
        {
            bool satisfied = false;
            int done = 0;
            // A zero-cycle request observes the initial Freeze without releasing it.
            // Subsequent requests check only the newly reached Freeze.
            int count = 0;
            do
            {
                var result = target.StepCycles(count, cycle =>
                {
                    if (!AtFreeze(step.Index, cycle)) return false;
                    if (cycle == count) satisfied = Check(step, row);
                    return true;
                });
                done += result.steps;
                row["cyclesStepped"] = done;
                row["satisfied"] = satisfied;
                if (result.failure != null) return Fail(row, result.failure);
                count = 1;
            } while (!satisfied && done < step.Count && RemainingMs > 0);
            if (!satisfied && done < step.Count) return Fail(row, ScenarioBudgetFailure);
            return satisfied;
        }

        private bool Poll(ScenarioStep step, JsonObject row)
        {
            long start = target.NowMs;
            long timeout = start + step.Count;
            while (true)
            {
                bool satisfied = Check(step, row);
                long now = target.NowMs;
                row["satisfied"] = satisfied;
                row["waitedMs"] = now - start;
                if (satisfied || now >= timeout) return satisfied;
                if (now >= deadline) return Fail(row, ScenarioBudgetFailure);
                target.Sleep((int)Math.Min(step.PollMs, Math.Min(timeout, deadline) - now));
            }
        }

        private bool Check(ScenarioStep step, JsonObject row)
        {
            bool matched = true;
            var checks = new JsonArray();
            foreach (var pair in step.Values)
            {
                var (type, actual) = target.ReadWithRefresh(pair.Key);
                bool ok = ValuesMatch(actual, pair.Value, step.Tolerance);
                matched &= ok;
                checks.Add(new JsonObject { ["name"] = pair.Key, ["type"] = type, ["expected"] = pair.Value?.DeepClone(),
                    ["actual"] = ToJson(actual), ["ok"] = ok });
            }
            row["checks"] = checks;
            return matched;
        }

        private sealed class CycleTrace
        {
            private readonly List<string> active;
            private readonly Dictionary<string, object?> previous = new Dictionary<string, object?>(StringComparer.Ordinal);
            private readonly IPlcSimScenarioTarget target;
            private readonly int limit;
            private readonly JsonArray events = new JsonArray();
            private readonly JsonArray errors = new JsonArray();
            private bool initialized;
            private int eventCycle = -1;
            private JsonArray? changes;
            public JsonObject Data { get; }

            public CycleTrace(Scenario scenario, IPlcSimScenarioTarget target)
            {
                this.target = target;
                limit = scenario.MaxTraceEvents;
                active = new List<string>(scenario.TraceTags);
                Data = new JsonObject { ["tags"] = new JsonArray(active.Select(name => (JsonNode)name).ToArray()),
                    ["events"] = events, ["truncated"] = false, ["readErrors"] = errors };
            }

            public void Sample(int stepIndex, int cycle, bool initialFreeze)
            {
                if (initialFreeze && initialized) return;
                initialized = true;
                for (int i = 0; i < active.Count;)
                {
                    string name = active[i];
                    object? value;
                    try { value = target.Read(name).value; }
                    catch (Exception ex)
                    {
                        errors.Add(new JsonObject { ["name"] = name, ["message"] = ex.Message });
                        active.RemoveAt(i);
                        previous.Remove(name);
                        continue;
                    }
                    Observe(stepIndex, cycle, name, value);
                    previous[name] = value;
                    i++;
                }
            }

            // A successful write is observable at this Freeze, including the final one. Keep a single event per cycle.
            public void Observe(int stepIndex, int cycle, string name, object? value)
            {
                if (!previous.TryGetValue(name, out var before) || Equals(before, value)) return;
                previous[name] = value;
                if (eventCycle != cycle)
                {
                    if (events.Count == limit) { Data["truncated"] = true; return; }
                    eventCycle = cycle;
                    changes = new JsonArray();
                    events.Add(new JsonObject { ["cycle"] = cycle, ["step"] = stepIndex, ["changes"] = changes });
                }
                changes!.Add(new JsonObject { ["name"] = name, ["before"] = ToJson(before), ["after"] = ToJson(value) });
            }
        }
    }
}
