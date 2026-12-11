using System.Text.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Runtime;
using TiaMcp.OnlineChannels.ModelContextProtocol;
using TiaMcp.OnlineChannels.Runtime;

namespace TiaMcp.PlcWorker.Runtime
{
    // S7-PLCSIM Advanced channel (official .NET API, late-bound at run time; see PlcSimAdvancedChannel).
    // After powerOn, download the program to the running instance with DownloadPlc before running it.
    // Lifecycle changes, writes and scenarios default to preview and need explicit confirmation to execute.
    // Nothing here saves, compiles or downloads a TIA project, and no physical PLC is involved.
    public sealed class PlcSimAdvancedReport
    {
        public bool? Ok { get; set; }
        public string? Message { get; set; }
        public JsonObject? Data { get; set; }
        public JsonObject? Meta { get; set; }
    }

    public sealed class PlcSimAdvancedAdapter
    {
        private static readonly Stopwatch ScenarioClock = Stopwatch.StartNew();
        private readonly Func<string, PlcSimApi> loadScenarioApi;

        public PlcSimAdvancedAdapter() : this(PlcSimAdvancedChannel.Load) { }
        internal PlcSimAdvancedAdapter(Func<string, PlcSimApi> loadScenarioApi) => this.loadScenarioApi = loadScenarioApi;

        // Only these reviewed operations can cross this module boundary.
        public JsonObject ExecutePlcSimAdvanced(JsonObject request)
        {
            var operation = (string?)request["operation"] ?? "";
            if (!new[] {
                    "ReadPlcSimAdvancedInstances", "ManagePlcSimAdvancedInstance", "ReadPlcSimAdvancedTags", "WritePlcSimAdvancedTags",
                        "RunPlcSimAdvancedTestScenario"
                }.Contains(operation, StringComparer.Ordinal))
                throw new ArgumentException("Unknown PLCSIM Advanced operation.");
            var method = typeof(PlcSimAdvancedAdapter).GetMethod(operation)!;
            var arguments = request["arguments"]!.AsObject();
            var values = method.GetParameters().Select(parameter => arguments.TryGetPropertyValue(parameter.Name!, out var value)
                ? value!.Deserialize(parameter.ParameterType) : parameter.DefaultValue).ToArray();
            var result = method.Invoke(this, values);
            return JsonSerializer.SerializeToNode(result)!.AsObject();
        }

        private static JsonObject PlcSimSafety(bool changesInstance, bool writesValues) => new JsonObject
        {
            ["target"] = PlcSimAdvancedLogic.VirtualControllerTarget,
            ["changesInstanceState"] = changesInstance,
            ["writesValues"] = writesValues,
            ["touchesTiaProject"] = false
        };

        internal static PlcSimAdvancedReport RunPlcSimTool(string tool, bool? dryRun, Func<JsonObject, JsonObject, string> body)
        {
            var meta = ResponseMeta.Basic(false);
            if (dryRun != null) meta["dryRun"] = dryRun;
            meta["tool"] = tool;
            var data = new JsonObject();
            var sw = Stopwatch.StartNew();
            try
            {
                var message = body(data, meta);
                // A body may downgrade the verdict itself (tags not written, scenario assertions failed) - keep it.
                // envelope: legacy-plcsim-complete: Complete would replace the body's operationSuccess with the API verdict.
                meta["success"] = true; meta["apiCallSuccess"] = true;
                if (meta["operationSuccess"] == null) meta["operationSuccess"] = true;
                return new PlcSimAdvancedReport { Ok = meta["operationSuccess"]!.GetValue<bool>(), Message = message, Data = data, Meta = meta };
            }
            catch (Exception ex)
            {
                var cause = ex is System.Reflection.TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                var native = (cause as PlcSimInvocationException)?.InnerException;
                if (cause.GetType().Name == "SimulationRuntimeException") native = cause;
                int? errorCode = native == null ? null : RuntimeErrorCode(native);
                // envelope: legacy-plcsim-failure: Failed would append dataComplete, which this executor does not set.
                meta["success"] = false; meta["operationSuccess"] = false; meta["apiCallSuccess"] = false;
                if (cause is PlcSimAdvancedLogic.InvalidScenarioFieldException field)
                {
                    meta["parameter"] = field.Field;
                    meta["mayHaveChanged"] = false;
                }
                meta["status"] = cause is KeyNotFoundException && meta["parameter"]?.ToString() == "instanceName" ? "NOT_FOUND"
                      : cause is ArgumentException ? "InvalidParams" : cause is NotSupportedException ? "NotSupported"
                    : cause is PlcSimApiUnavailableException ? "ApiNotFound"
                    : errorCode == -4 // ERuntimeErrorCode.DoesNotExist
                        ? "NOT_FOUND" : "ReadOrWriteFailed";
                if (tool == "ManagePlcSimAdvancedInstance" && (bool?)meta["mayHaveChanged"] == true && data["executed"] == null
                    && native != null && PlcSimAdvancedLogic.RefusedUnchanged((string?)data["action"], native.GetType().Name, errorCode,
                        data["stateBefore"] as JsonObject, data["stateAfter"] as JsonObject, (bool?)data["registeredAfter"],
                        data["communicationInterfaceRoute"] != null) is string condition)
                {
                    meta["status"] = condition;
                    meta["mayHaveChanged"] = false;
                }
                if (meta["status"]?.ToString() == "NOT_FOUND") meta["nativeMessage"] = cause.Message;
                meta["error"] = cause.Message;
                return new PlcSimAdvancedReport { Ok = false, Message = tool + " failed: " + cause.Message, Data = data, Meta = meta };
            }
            finally { meta["elapsedMs"] = sw.ElapsedMilliseconds; }
        }

        private static int? RuntimeErrorCode(Exception cause)
        {
            try
            {
                var property = cause.GetType().Name == "SimulationRuntimeException"
                    ? cause.GetType().GetProperties().FirstOrDefault(p => p.PropertyType.Name == "ERuntimeErrorCode") : null;
                return property?.GetValue(cause) is Enum code ? Convert.ToInt32(code) : null;
            }
            catch (Exception) /* swallow(probe-optional): preserve the native failure if its code cannot be read */
            { return null; }
        }

        public PlcSimAdvancedReport ReadPlcSimAdvancedInstances(bool includeState = true, string apiPath = "", string memberFilter = "")
            => RunPlcSimTool("ListPlcSimAdvancedInstances", null, (data, meta) =>
            {
                var api = PlcSimAdvancedChannel.Load(apiPath);
                data["api"] = PlcSimAdvancedChannel.Describe(api);
                var items = new JsonArray();
                foreach (var (name, id) in PlcSimAdvancedChannel.RegisteredInstances(api))
                {
                    var o = new JsonObject { ["name"] = name, ["id"] = id };
                    if (includeState)
                    {
                        object? instance = null;
                        try
                        {
                            instance = PlcSimAdvancedChannel.Acquire(api, name); foreach (var kv in PlcSimAdvancedChannel.InstanceState(instance)) o[kv.Key] =
                                kv.Value?.DeepClone();
                            if (!string.IsNullOrWhiteSpace(memberFilter)) o["members"] = PlcSimAdvancedChannel.DescribeMembers(instance, memberFilter.Trim());
                        }
                        catch (Exception ex) { o["stateError"] = ex.Message; PlcSimAdvancedChannel.Forget(name); }
                    }
                    items.Add(o);
                }
                data["instances"] = items;
                if (!string.IsNullOrWhiteSpace(memberFilter)) data["managerMembers"] = PlcSimAdvancedChannel.DescribeManagerMembers(api, memberFilter.Trim());
                data["safety"] = PlcSimSafety(false, false);
                meta["dataComplete"] = items.All(i => i?["stateError"] == null);
                return items.Count + " PLCSIM Advanced instance(s) registered (API " + api.Version + ").";
            });

        public PlcSimAdvancedReport ManagePlcSimAdvancedInstance(string instanceName, string action, string cpuType = "", int timeoutMs = 60000,
                bool confirmInstanceChange = false, bool dryRun = true, string apiPath = "", string communicationInterface = "")
            => RunPlcSimTool("ManagePlcSimAdvancedInstance", dryRun, (data, meta) =>
            {
                var name = PlcSimAdvancedLogic.RequireInstanceName(instanceName);
                var act = PlcSimAdvancedLogic.NormalizeAction(action);
                if (!string.IsNullOrWhiteSpace(communicationInterface) && act != "register" && act != "powerOn")
                    throw new ArgumentException("communicationInterface applies to register / powerOn only.");
                if (timeoutMs < 1000 || timeoutMs > 600000) throw new ArgumentException("timeoutMs must be between 1000 and 600000.");
                var api = PlcSimAdvancedChannel.Load(apiPath);
                data["api"] = PlcSimAdvancedChannel.Describe(api);
                data["instance"] = name; data["action"] = act;
                data["safety"] = PlcSimSafety(true, false);
                bool IsRegistered() => PlcSimAdvancedChannel.RegisteredInstances(api).Any(r => r.name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var registered = IsRegistered();
                data["registeredBefore"] = registered;
                object? instance = null;
                try
                {
                    if (registered)
                    {
                        instance = PlcSimAdvancedChannel.Acquire(api, name);
                        data["stateBefore"] = PlcSimAdvancedChannel.InstanceState(instance);
                    }
                    if (act == "register" && registered) throw new ArgumentException("Instance '" + name + "' is already registered; use powerOn/run instead.");
                    if (act != "register" && !registered)
                    {
                        meta["parameter"] = "instanceName";
                        throw new KeyNotFoundException($"PLCSIM Advanced instance '{name}' is not registered.");
                    }
                    if (dryRun || !confirmInstanceChange)
                    {
                        meta["mayHaveChanged"] = false;
                        data["executed"] = false;
                        if (!dryRun && !confirmInstanceChange) data["refusal"] = "confirmInstanceChange=true is required to execute.";
                        return "Preview: would " + act + " PLCSIM Advanced instance '" + name + "'"
                            + (registered ? " (current state " + data["stateBefore"]?["operatingState"] + ")" : " (not registered yet)")
                            + ". Set dryRun=false and confirmInstanceChange=true to execute.";
                    }
                    meta["mayHaveChanged"] = true;
                    if (act == "register")
                    {
                        PlcSimAdvancedChannel
                            .Dispose(PlcSimAdvancedChannel.Register(api, name, cpuType));   // the registration handle; the cached interface is opened below
                        instance = PlcSimAdvancedChannel.Acquire(api, name);
                        if (!string.IsNullOrWhiteSpace(communicationInterface))
                        {
                            // The instance exists from here on - a setter failure must say so instead of looking like a failed registration.
                            var detail = new JsonObject(); data["communicationInterfaceRoute"] = detail;
                            try {
                                data["communicationInterface"] = PlcSimAdvancedChannel.SetCommunicationInterface(api, instance, communicationInterface, detail);
                            }
                            catch (Exception ex) {
                                throw new InvalidOperationException("Instance '" + name + "' was registered, but communicationInterface '"
                                        + communicationInterface + "' could not be applied: " + ex.Message
                                        + " (powerOff + unregister it, or keep its current setting).", ex);
                            }
                        }
                    }
                    else
                    {
                        if (act == "powerOn" && !string.IsNullOrWhiteSpace(communicationInterface))
                        {
                            var detail = new JsonObject(); data["communicationInterfaceRoute"] = detail;
                            data["communicationInterface"] = PlcSimAdvancedChannel.SetCommunicationInterface(api, instance!, communicationInterface, detail);
                        }
                        var runtimeCode = PlcSimAdvancedChannel.Lifecycle(instance!, act, timeoutMs);
                        if (runtimeCode != null) data["runtimeErrorCode"] = runtimeCode;
                        if (act == "unregister") { PlcSimAdvancedChannel.Forget(name); instance = null; }
                        else if (act == "powerOff" || act == "memoryReset") PlcSimAdvancedChannel
                            .Forget(name);   // the tag list is stale after these; the next call reopens
                    }
                    meta["mayHaveChanged"] = true;
                    data["executed"] = true;
                    data["api"] = PlcSimAdvancedChannel.Describe(api);   // networkMode after the action, not the call-start snapshot
                    if (instance != null) data["stateAfter"] = PlcSimAdvancedChannel.InstanceState(instance);
                    data["registeredAfter"] = IsRegistered();
                    var stateNow = instance == null ? "" : Convert.ToString(data["stateAfter"]?["operatingState"]) ?? "";
                    return act + " executed on PLCSIM Advanced instance '" + name + "'"
                        + (instance != null ? "; state now " + (stateNow.Length == 0 ? "(powered off - no operating state until the next powerOn)" : stateNow)
                            : "")
                        + ".";
                }
                catch (Exception error)
                {
                    bool? registeredAfter = !registered && act != "register" ? false : null;
                    if (instance != null && (bool?)meta["mayHaveChanged"] == true && error is not ArgumentException)
                    {
                        JsonObject? stateAfter = null;
                        try { stateAfter = PlcSimAdvancedChannel.InstanceState(instance); }
                        catch (Exception) /* swallow(probe-optional): a dead handle cannot report the state after the failed action */ { }
                        try { registeredAfter = IsRegistered(); }
                        catch (Exception) /* swallow(probe-optional): an unavailable registry cannot establish whether the instance survived */ { }
                        data["stateAfter"] = stateAfter;
                        data["registeredAfter"] = registeredAfter;
                    }
                    if (registeredAfter == false || act is "unregister" or "powerOff" or "memoryReset")
                        PlcSimAdvancedChannel.Forget(name);
                    throw;
                }
            });

        public PlcSimAdvancedReport ReadPlcSimAdvancedTags(string instanceName, string namesJson = "", string areaFilter = "", string nameContains = "",
                int offset = 0, int limit = 200, string apiPath = "")
            => RunPlcSimTool("GetPlcSimAdvancedTags", null, (data, meta) =>
            {
                var name = PlcSimAdvancedLogic.RequireInstanceName(instanceName);
                if (offset < 0 || limit < 1 || limit > PlcSimAdvancedLogic.MaxTagsPerCall)
                    throw new ArgumentException("offset must be >= 0 and limit between 1 and " + PlcSimAdvancedLogic.MaxTagsPerCall + ".");
                var names = PlcSimAdvancedLogic.ParseNameList(namesJson, "namesJson");
                var api = PlcSimAdvancedChannel.Load(apiPath);
                data["api"] = PlcSimAdvancedChannel.Describe(api);
                data["instance"] = name;
                data["safety"] = PlcSimSafety(false, false);
                object? instance = null;
                try
                {
                    instance = PlcSimAdvancedChannel.Acquire(api, name);
                    data["state"] = PlcSimAdvancedChannel.OperatingState(instance);
                    PlcSimAdvancedChannel.EnsureTagList(api, name, instance, names.Count == 0);   // listing always refreshes; reads reuse the cached list
                    data["interface"] = PlcSimAdvancedChannel.CacheState(name);
                    var items = new JsonArray();
                    if (names.Count > 0)
                    {
                        var failures = 0;
                        foreach (var tag in names)
                        {
                            var o = new JsonObject { ["name"] = tag };
                            try
                            {
                                var (type, value) = PlcSimAdvancedChannel.ReadWithRefresh(api, name, instance, tag);
                                o["type"] = type; o["value"] = PlcSimAdvancedLogic.ToJson(value);
                                if (value == null) o["note"] = "non-primitive (struct/array): read elements individually";
                            }
                            catch (Exception ex) { o["error"] = ex.Message; failures++; }
                            items.Add(o);
                        }
                        data["items"] = items;
                        meta["dataComplete"] = failures == 0;
                        return "Read " + (names.Count - failures) + "/" + names.Count + " tag(s) from PLCSIM Advanced instance '" + name + "' (state "
                            + data["state"] + ").";
                    }
                    var tags = PlcSimAdvancedChannel.Tags(instance);
                    if (!string.IsNullOrWhiteSpace(areaFilter)) tags = tags.Where(t => t.Area.Equals(areaFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (!string.IsNullOrWhiteSpace(nameContains)) tags = tags
                        .Where(t => t.Name.IndexOf(nameContains.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    foreach (var t in tags.Skip(offset).Take(limit))
                        items
                            .Add(new JsonObject {
                                ["name"] = t.Name, ["area"] = t.Area, ["dataType"] = t.DataType, ["primitiveType"] = t.PrimitiveType, ["offset"] = t.Offset,
                                    ["bit"] = t.Bit, ["size"] = t.Size
                            });
                    data["items"] = items; data["totalCount"] = tags.Count; data["offset"] = offset; data["limit"] = limit;
                    meta["dataComplete"] = offset + items.Count >= tags.Count;
                    return items.Count + " of " + tags.Count + " tag(s) listed for PLCSIM Advanced instance '" + name + "' (state " + data["state"] + ").";
                }
                catch (Exception) { PlcSimAdvancedChannel.Forget(name); throw; }
            });

        public PlcSimAdvancedReport WritePlcSimAdvancedTags(string instanceName, string valuesJson, bool confirmWrite = false, bool dryRun = true,
                string apiPath = "")
            => RunPlcSimTool("WritePlcSimAdvancedTags", dryRun, (data, meta) =>
            {
                var name = PlcSimAdvancedLogic.RequireInstanceName(instanceName);
                var values = PlcSimAdvancedLogic.ParseValueMap(valuesJson, "valuesJson");
                var api = PlcSimAdvancedChannel.Load(apiPath);
                data["api"] = PlcSimAdvancedChannel.Describe(api);
                data["instance"] = name;
                data["safety"] = PlcSimSafety(false, !dryRun && confirmWrite);
                var execute = !dryRun && confirmWrite;
                if (!dryRun && !confirmWrite) data["refusal"] = "confirmWrite=true is required to write.";
                object? instance = null;
                try
                {
                    instance = PlcSimAdvancedChannel.Acquire(api, name);
                    data["state"] = PlcSimAdvancedChannel.OperatingState(instance);
                    PlcSimAdvancedChannel.EnsureTagList(api, name, instance);
                    data["interface"] = PlcSimAdvancedChannel.CacheState(name);
                    var items = new JsonArray();
                    var failures = 0;
                    foreach (var kv in values)
                    {
                        var o = new JsonObject { ["name"] = kv.Key, ["requested"] = kv.Value?.DeepClone() };
                        try
                        {
                            var (type, current) = PlcSimAdvancedChannel.ReadWithRefresh(api, name, instance, kv.Key);
                            o["type"] = type; o["before"] = PlcSimAdvancedLogic.ToJson(current);
                            // The existing read supplies the target type; admission adds no native call.
                            var converted = RuntimeToolContract.SimulationValue(kv.Value, type, dryRun, confirmWrite);
                            o["converted"] = PlcSimAdvancedLogic.ToJson(converted);
                            if (execute)
                            {
                                o["writeAttempted"] = true;
                                meta["mayHaveChanged"] = true;
                                PlcSimAdvancedChannel.WriteWithRefresh(api, name, instance, kv.Key, kv.Value);
                                o["written"] = true;
                                var actual = PlcSimAdvancedChannel.Read(api, instance, kv.Key).value;
                                o["readBack"] = PlcSimAdvancedLogic.ToJson(actual);
                                o["writeOutcomeKnown"] = true;
                                o["verified"] = PlcSimAdvancedLogic.ValuesMatch(actual, kv.Value, 0);
                                if (o["verified"]!.GetValue<bool>() == false) { o["error"] = "Write readback differs from the requested value."; failures++; }
                            }
                            else o["written"] = false;
                        }
                        catch (Exception ex) { o["error"] = ex.Message; failures++; }
                        items.Add(o);
                        if (o["writeAttempted"]?.GetValue<bool>() == true && o["writeOutcomeKnown"]?.GetValue<bool>() != true)
                        { meta["outcomeUnknown"] = true; break; }
                    }
                    data["items"] = items; data["executed"] = execute;
                    meta["mayHaveChanged"] = items.Any(i => i?["writeAttempted"]?.GetValue<bool>() == true);
                    meta["dataComplete"] = failures == 0;
                    meta["operationSuccess"] =
                        failures == 0;   // A failed write must fail the operation (TIA V21 / PLCSIM Advanced, 2026-09-21; docs/reference/real-machine-ledger.md).
                    return (execute ? "Wrote " : "Preview: would write ") + (values.Count - failures) + "/" + values.Count
                        + " tag(s) on PLCSIM Advanced instance '" + name + "'" + (execute ? "." : ". Set dryRun=false and confirmWrite=true to write.");
                }
                catch (Exception) { PlcSimAdvancedChannel.Forget(name); throw; }
            });

        private sealed class ScenarioTarget(PlcSimApi api, string name, object instance) : IPlcSimScenarioTarget
        {
            public long NowMs => ScenarioClock.ElapsedMilliseconds;
            public void Sleep(int ms) => Thread.Sleep(ms);
            public string OperatingState() => PlcSimAdvancedChannel.OperatingState(instance);
            public string? Lifecycle(string action, int timeoutMs) => PlcSimAdvancedChannel.Lifecycle(instance, action, timeoutMs);
            public string WriteWithRefresh(string tag, JsonNode? value) => PlcSimAdvancedChannel.WriteWithRefresh(api, name, instance, tag, value);
            public (string, object?) ReadWithRefresh(string tag) => PlcSimAdvancedChannel.ReadWithRefresh(api, name, instance, tag);
            public (string, object?) Read(string tag) => PlcSimAdvancedChannel.Read(api, instance, tag);
            public void Write(string tag, string type, JsonNode? value) => PlcSimAdvancedChannel.WriteTyped(api, instance, tag, type, value);
            public (int steps, long waitedMs, string finalState, string? failure) StepCycles(int count, Func<int, bool> atFreeze) =>
                PlcSimAdvancedChannel.StepCycles(instance, count, PlcSimAdvancedLogic.SyncPointWaitMs, PlcSimAdvancedLogic.SyncPointPollMs, atFreeze);
        }

        public PlcSimAdvancedReport RunPlcSimAdvancedTestScenario(string scenarioJson, bool confirmRun = false, bool dryRun = true, string apiPath = "")
            => RunPlcSimTool("RunPlcSimAdvancedTestScenario", dryRun, (data, meta) =>
            {
                var scenario = PlcSimAdvancedLogic.ParseScenario(scenarioJson);
                data["plan"] = PlcSimAdvancedLogic.ScenarioPlan(scenario);
                data["safety"] = PlcSimSafety(scenario.Steps.Any(s => s.Kind == "powerOn" || s.Kind == "run" || s.Kind == "stop"
                    || s.Kind == "cycles" || s.Kind == "waitUntil" && scenario.Mode == "singleStep"),
                    scenario.PlantModel != null || scenario.Steps.Any(s => s.Kind == "write"));
                var execute = !dryRun && confirmRun;
                if (!execute)
                {
                    meta["mayHaveChanged"] = false; data["executed"] = false;
                    if (!dryRun && !confirmRun) data["refusal"] = "confirmRun=true is required to execute.";
                    return "Preview: scenario with " + scenario.Steps.Count + " step(s) on PLCSIM Advanced instance '" + scenario.Instance
                        + "' validated. Set dryRun=false and confirmRun=true to execute.";
                }
                long startedMs = ScenarioClock.ElapsedMilliseconds;
                var api = loadScenarioApi(apiPath);
                data["api"] = PlcSimAdvancedChannel.Describe(api);
                object? instance = null;
                string? originalMode = null;
                data["steps"] = new JsonArray();
                PlcSimScenarioRunner result;
                try
                {
                    instance = PlcSimAdvancedChannel.Acquire(api, scenario.Instance);
                    data["stateBefore"] = PlcSimAdvancedChannel.InstanceState(instance);
                    PlcSimAdvancedChannel.EnsureTagList(api, scenario.Instance, instance);
                    data["interface"] = PlcSimAdvancedChannel.CacheState(scenario.Instance);
                    if (scenario.Mode == "singleStep")
                    {
                        meta["mayHaveChanged"] = true;
                        originalMode = Convert.ToString(data["stateBefore"]?["operatingMode"]);
                        data["operatingModeApplied"] = PlcSimAdvancedChannel.SetOperatingMode(api, instance, "singleStep");
                    }
                    result = PlcSimScenarioRunner.Run(scenario, new ScenarioTarget(api, scenario.Instance, instance), startedMs);
                    data["steps"] = result.Steps;
                    if (result.Trace != null) data["trace"] = result.Trace;
                    if (result.PlantModel is JsonObject modelState) data["plantModel"] = modelState;
                    if (result.BudgetExceeded) data["budgetExceeded"] = true;
                    if (result.OutcomeUnknown) meta["outcomeUnknown"] = true;
                }
                finally
                {
                    if (instance != null && originalMode != null)
                    {
                        try { PlcSimAdvancedChannel.SetOperatingMode(api, instance, originalMode); data["operatingModeRestored"] = originalMode; }
                        catch (Exception ex) { data["operatingModeRestoreError"] = ex.Message; }
                    }
                    if (instance != null) { try { data["stateAfter"] = PlcSimAdvancedChannel.InstanceState(instance); } catch (Exception) /* swallow(probe-optional): a failed final-state probe invalidates the cached interface without replacing the scenario result. */ { PlcSimAdvancedChannel.Forget(scenario.Instance); } }
                }
                data["executed"] = true;
                if (!result.OutcomeUnknown && data["operatingModeRestoreError"] == null) meta["writeOutcomeKnown"] = true;
                int executedSteps = result.Steps.Count, passed = result.AssertionsPassed, failed = result.FailedSteps;
                data["executedSteps"] = executedSteps; data["assertionsPassed"] = passed; data["failedSteps"] = failed;
                data["verdict"] = result.Passed ? "passed" : "failed";
                // A failed scenario must fail the operation (V21 / PLCSIM Advanced, 2026-09-21; docs/reference/real-machine-ledger.md).
                meta["operationSuccess"] = result.Passed;
                meta["mayHaveChanged"] = true;
                meta["dataComplete"] = result.DataComplete;
                return "Scenario " + (result.Passed ? "PASSED" : "FAILED") + ": " + executedSteps + "/" + scenario.Steps.Count + " step(s) executed, " + passed
                    + " assertion(s) passed, " + failed + " failed on PLCSIM Advanced instance '" + scenario.Instance + "'.";
            });
    }
}
