using System;
using System.Text.Json.Nodes;
using TiaMcp.PlcWorker.Runtime;
using Xunit;
using TiaMcp.OnlineChannels.Runtime;

namespace TiaMcp.Offline.Tests;

public sealed class PlcSimWorkerFailureTests
{
    private const string Manage = "ManagePlcSimAdvancedInstance";
    private enum ERuntimeErrorCode : long { DoesNotExist = -4, IsEmpty = -52 }
    private sealed class SimulationRuntimeException(ERuntimeErrorCode code) : Exception("native failure")
    {
        public ERuntimeErrorCode ErrorCode => code;
    }
    private sealed class OtherRuntimeException(ERuntimeErrorCode code) : Exception("native failure")
    {
        public ERuntimeErrorCode ErrorCode => code;
    }

    private sealed class Instance(Exception failure)
    {
        public void Run() => throw failure;
        public void PowerOn() => throw failure;
    }

    private static class MissingInstanceManager
    {
        public static string NetworkMode => throw new SimulationRuntimeException(ERuntimeErrorCode.DoesNotExist);
    }

    [Fact]
    public void Raw_missing_instance_from_network_mode_is_not_found()
    {
        var api = new PlcSimApi { Manager = typeof(MissingInstanceManager) };
        var report = PlcSimAdvancedAdapter.RunPlcSimTool(Manage, false, (_, _) => PlcSimAdvancedChannel.NetworkMode(api)!);
        Assert.False(report.Ok);
        Assert.Equal("NOT_FOUND", (string?)report.Meta!["status"]);
        Assert.Equal("native failure", (string?)report.Meta["nativeMessage"]);
        Assert.Equal(Manage + " failed: native failure", report.Message);
    }

    [Theory]
    [InlineData(Manage, true, null, "Stop", true, -52, true)]
    [InlineData("WritePlcSimAdvancedTags", true, null, "Stop", true, -52, false)]
    [InlineData(Manage, false, null, "Stop", true, -52, false)]
    [InlineData(Manage, null, null, "Stop", true, -52, false)]
    [InlineData(Manage, true, true, "Stop", true, -52, false)]
    [InlineData(Manage, true, false, "Stop", true, -52, false)]
    [InlineData(Manage, true, null, "Run", true, -52, false)]
    [InlineData(Manage, true, null, null, true, -52, false)]
    [InlineData(Manage, true, null, "Stop", false, -52, false)]
    [InlineData(Manage, true, null, "Stop", null, -52, false)]
    [InlineData(Manage, true, null, "Stop", true, -53, false)]
    [InlineData(Manage, true, null, "Stop", true, -52, false, true)]
    public void Only_a_dispatched_empty_run_with_confirming_probes_proves_no_change(string tool, bool? mayHaveChanged, bool? executed,
        string? state, bool? registered, int code, bool refused, bool changed = false)
    {
        var report = LifecycleFailure(tool, "run", code, state, registered, mayHaveChanged, executed, false, changed);
        Assert.False(report.Ok);
        Assert.Equal(refused ? "plcsim-no-program-loaded" : "ReadOrWriteFailed", (string?)report.Meta!["status"]);
        Assert.Equal(refused ? false : mayHaveChanged, (bool?)report.Meta["mayHaveChanged"]);
        Assert.Equal(tool + " failed: PLCSIM Advanced Run failed: SimulationRuntimeException: native failure", report.Message);
    }

    [Theory]
    [InlineData("powerOn", -28, true, false, false, "plcsim-invalid-configuration")]
    [InlineData("run", -14, true, false, false, "plcsim-instance-not-running")]
    [InlineData("powerOn", -28, true, true, false, null)]
    [InlineData("powerOn", -28, true, false, true, null)]
    [InlineData("run", -14, true, false, true, null)]
    [InlineData("powerOn", -28, false, false, false, null)]
    [InlineData("run", -28, true, false, false, null)]
    [InlineData("powerOn", -53, true, false, false, null)]
    public void Powered_off_instance_requires_a_matching_native_refusal_and_snapshot(string action, int code, bool registered,
        bool interfaceRequested, bool changed, string? condition)
    {
        var report = LifecycleFailure(Manage, action, code, "Off", registered, true, null, interfaceRequested, changed);
        Assert.False(report.Ok);
        Assert.Equal(condition ?? "ReadOrWriteFailed", (string?)report.Meta!["status"]);
        Assert.Equal(condition == null, (bool?)report.Meta["mayHaveChanged"]);
        string method = action == "powerOn" ? "PowerOn" : "Run";
        Assert.Equal(Manage + " failed: PLCSIM Advanced " + method + " failed: SimulationRuntimeException: native failure", report.Message);
    }

    private static PlcSimAdvancedReport LifecycleFailure(string tool, string action, int code, string? state, bool? registered,
        bool? mayHaveChanged, bool? executed, bool interfaceRequested, bool changed)
    {
        var instance = new Instance(new SimulationRuntimeException((ERuntimeErrorCode)code));
        return PlcSimAdvancedAdapter.RunPlcSimTool(tool, false, (data, meta) => {
            data["action"] = action;
            var before = new JsonObject { ["operatingState"] = state, ["communicationInterface"] = "TCPIP", ["controllerIP"] = new JsonArray() };
            data["stateBefore"] = before;
            data["stateAfter"] = before.DeepClone();
            if (changed) data["stateAfter"]!["communicationInterface"] = "Softbus";
            if (interfaceRequested) data["communicationInterfaceRoute"] = new JsonObject();
            data["registeredAfter"] = registered;
            data["executed"] = executed;
            meta["mayHaveChanged"] = mayHaveChanged;
            return PlcSimAdvancedChannel.Lifecycle(instance, action, 1000)!;
        });
    }

    [Fact]
    public void Registration_failure_keeps_its_recovery_instruction_even_when_the_inner_code_is_missing_instance()
    {
        const string message = "Instance 'PLC_1' was registered, but communicationInterface 'TCPIP' could not be applied: " +
            "native failure (powerOff + unregister it, or keep its current setting).";
        var report = PlcSimAdvancedAdapter.RunPlcSimTool(Manage, false, (data, meta) => {
            data["action"] = "register";
            meta["mayHaveChanged"] = true;
            throw new InvalidOperationException(message, new SimulationRuntimeException(ERuntimeErrorCode.DoesNotExist));
        });
        Assert.Equal(Manage + " failed: " + message, report.Message);
        Assert.Equal(message, (string?)report.Meta!["error"]);
        Assert.Equal("ReadOrWriteFailed", (string?)report.Meta["status"]);
        Assert.True((bool?)report.Meta["mayHaveChanged"]);
    }

    [Theory]
    [InlineData(-4L, true, "NOT_FOUND")]
    [InlineData(long.MaxValue, true, "ReadOrWriteFailed")]
    [InlineData(-52L, false, "ReadOrWriteFailed")]
    public void Only_a_readable_native_code_classifies_an_invocation_failure(long code, bool native, string status)
    {
        Exception failure = native ? new SimulationRuntimeException((ERuntimeErrorCode)code) : new OtherRuntimeException((ERuntimeErrorCode)code);
        var report = PlcSimAdvancedAdapter.RunPlcSimTool(Manage, false, (data, meta) => {
            meta["mayHaveChanged"] = true;
            data["action"] = "run";
            data["registeredAfter"] = true;
            data["stateAfter"] = new JsonObject { ["operatingState"] = "Stop" };
            return PlcSimAdvancedChannel.Lifecycle(new Instance(failure), "run", 1000)!;
        });
        string message = "PLCSIM Advanced Run failed: " + failure.GetType().Name + ": native failure";
        Assert.Equal(status, (string?)report.Meta!["status"]);
        Assert.Equal(message, (string?)report.Meta["error"]);
        Assert.Equal(status == "NOT_FOUND" ? message : null, (string?)report.Meta["nativeMessage"]);
        Assert.True((bool?)report.Meta["mayHaveChanged"]);
    }
}
