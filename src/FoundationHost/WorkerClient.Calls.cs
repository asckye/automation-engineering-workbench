#if TIA_FOUNDATION_TEST_HOST
extern alias toolpipeline;
using McpServer = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;
using ImportStagingTools = toolpipeline::TiaMcpServer.ModelContextProtocol.ImportStagingTools;
using WorkerSupervisorReplies = toolpipeline::TiaMcp.FoundationHost.WorkerSupervisorReplies;
using WorkerSupervisorState = toolpipeline::TiaMcp.FoundationHost.WorkerSupervisorState;
using ReleaseCatalogData = toolpipeline::TiaMcp.FoundationHost.ReleaseCatalogData;
using UnsettledCalls = toolpipeline::TiaMcp.FoundationHost.UnsettledCalls;
using LateCalls = toolpipeline::TiaMcp.FoundationHost.LateCalls;
using UnknownSettlement = toolpipeline::TiaMcp.FoundationHost.UnknownSettlement;
using CallSettlement = toolpipeline::TiaMcp.FoundationHost.CallSettlement;
using ResponseGuardTool = toolpipeline::TiaMcpServer.ModelContextProtocol.ResponseGuardTool;
#else
using McpServer = TiaMcpServer.ModelContextProtocol.McpServer;
using ImportStagingTools = TiaMcpServer.ModelContextProtocol.ImportStagingTools;
using ResponseGuardTool = TiaMcpServer.ModelContextProtocol.ResponseGuardTool;
#endif
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.WorkerChannel;
using TiaMcp.PlcWorker;
using TiaMcpServer.Siemens;

namespace TiaMcp.FoundationHost;
internal sealed partial class WorkerClient
{
    private string? secondaryProjectFile;
    private int? secondaryProcessId;
    private string? secondaryProcessStartUtc;
    internal Func<int, (bool Gone, string? StartUtc)> SecondaryProcessObservation { get; set; } = ReadPortalProcess;
    private static (bool Gone, string? StartUtc) ReadPortalProcess(int pid)
    {
        try
        {
            using var holder = Process.GetProcessById(pid);
            return holder.HasExited ? (true, null) : (false, holder.StartTime.ToUniversalTime()
                .ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (ArgumentException) { /* swallow(env-probe): no process exists with the recorded PID. */ return (true, null); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        { /* swallow(env-probe): access failure cannot establish that the holding process is gone. */ return (false, null); }
    }
    private int? observedBindingPid;
    internal int? ExitedBinding()
    {
        int? pid;
        IReadOnlyList<CallSettlement> settlements;
        lock (stateSync)
        {
            pid = attachedProcessId ?? (rebindPending ? rebindTarget?.ProcessId : null);
            string? start = attachedProcessId.HasValue ? hostProcessStartUtc : rebindTarget?.ProcessStartUtc;
            if (pid == null || start == null && observedBindingPid != pid || disconnecting) return null;
            var observed = ReadPortalProcess(pid.Value);
            if (!observed.Gone && (start == null || observed.StartUtc == null || observed.StartUtc == start)) return null;
            settlements = Unsettled.SettleExitedProcess(pid.Value, start);
        }
        foreach (var settlement in settlements) LateResults.ObserveSettlement(settlement);
        return pid;
    }
    private void RequireBindingProcess(string? operation)
    {
        if (!recovering && operation is ("Attach" or "BindProject" or "ConnectPortal" or "AttachOpenProject") && ExitedBinding() is int pid)
            throw RecoveryRefusal("session-lost", $"The bound TIA process (PID {pid}) exited. Call DisconnectPortal first, "
                + "then ConnectPortal with the intended processId and AttachOpenProject.");
    }
    private void ClearSecondaryRecord()
    {
        secondaryProjectFile = null; secondaryProcessId = null; secondaryProcessStartUtc = null;
    }
    private bool ForgetSecondaryIfHolderGone()
    {
        lock (stateSync)
        {
            if (secondaryProjectFile == null || secondaryProcessId is not int pid) return false;
            var observed = SecondaryProcessObservation(pid);
            if (!observed.Gone && (observed.StartUtc == null || secondaryProcessStartUtc == null
                || observed.StartUtc == secondaryProcessStartUtc)) return false;
            ClearSecondaryRecord();
            return true;
        }
    }
    private void RequireSecondaryHolder()
    {
        var observed = secondaryProcessId is int pid ? SecondaryProcessObservation(pid) : default;
        if (attachedProcessId != secondaryProcessId || observed.StartUtc == null || observed.StartUtc != secondaryProcessStartUtc
            || hostProcessStartUtc != secondaryProcessStartUtc)
            throw SecondaryHolderRefusal("ConnectPortal to that holding process before CloseProject secondaryProjectFile.");
    }
    private TiaMcp.Adapters.Contracts.AdapterPreconditionException SecondaryHolderRefusal(string next)
        => new("The secondary project is held by TIA PID " + secondaryProcessId + " (started " + secondaryProcessStartUtc + "). " + next,
            "secondaryProjectFile", false);
    internal static bool IsSecondaryProjectOperation(string operation, JsonObject arguments)
        => operation == "OpenProject" && (string?)arguments["openMode"] == "secondary"
            || operation == "CloseProject" && (string?)arguments["secondaryProjectFile"] is { Length: > 0 };

    internal async Task<JsonNode?> Observe(string operation, JsonObject arguments, CancellationToken token)
        => (await CallCore("HostObserve", new JsonObject { ["operation"] = operation, ["arguments"] = arguments.DeepClone() }, true, false, token)).Result;
    public async Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        => (await CallWithResolvedArguments(operation, arguments, token).ConfigureAwait(false)).Result;
    public Task<(JsonNode? Result, JsonObject Arguments)> CallWithResolvedArguments(string operation, JsonObject arguments, CancellationToken token)
        => CallCore(operation, arguments, false, false, token);

    private async Task<JsonObject> ResolveBatchArguments(string operation, JsonObject arguments, CancellationToken token)
    {
        var target = arguments;
        string key = "softwarePath";
        if (operation is not ("ExportBlocks" or "ExportTypes" or "ExportTagTables" or "ImportBlocksFromDirectory" or "ImportPlcProgramFromDirectory"
            or "ExportBlocksAsDocuments" or "ImportBlocksFromDocuments"))
        {
            if (arguments["request"] is not JsonObject request) return arguments;
            bool batch = operation switch {
                "plc-watch.ExecutePlcOrganisation" => (string?)request["Operation"] == "ExportPlcWatchTablesToDirectory",
                "plc-technology.ExecutePlcOrganisation" => (string?)request["Operation"] is "ExportTechnologyObjectsToDirectory"
                    or "ImportTechnologyObjectsFromDirectory",
                "plc-software.ExecutePlcOrganisation" => (string?)request["Operation"] == "SeedProjectFromReference"
                    && (string?)request["Action"] == "importBlockDirectory",
                _ => false
            };
            if (!batch) return arguments;
            target = request;
            key = "SoftwarePath";
        }
        if (target[key] is not JsonValue value || !value.TryGetValue<string>(out var path)) return arguments;
        string resolved = await ResolveSoftwarePath(path, token);
        if (resolved == path) return arguments;
        var copy = arguments.DeepClone().AsObject();
        (target == arguments ? copy : copy["request"]!)[key] = resolved;
        return copy;
    }

    private async Task<string> ResolveSoftwarePath(string softwarePath, CancellationToken token)
    {
        if (softwarePath.Contains('/')) return softwarePath;
        try
        {
            // The enclosing batch refreshes shared status while it still holds this lane.
            var (info, _) = await CallCore("ReadSoftwareInfo", new JsonObject { ["softwarePath"] = softwarePath }, false, false, token,
                refreshSharedStatus: false);
            if (info?["Meta"]?["softwarePath"] is JsonValue value && value.TryGetValue<string>(out var exact) && exact.Contains('/')) return exact;
            throw new InvalidDataException("The software info reply has no exact softwarePath.");
        }
        catch (Exception error)
        {
            // Only the lookup reached the worker. The enclosing batch has not been sent.
            error.Data["foundationRequestSent"] = false;
            throw;
        }
    }
    private string[] UnsettledRequestIds()
    {
        var calls = Unsettled.Snapshot();
        if (calls.Count > ChannelLimits.UnsettledRequestCount && Interlocked.Exchange(ref unsettledLimitReported, 1) == 0)
        {
            Console.Error.WriteLine("Worker transport limited unsettled request IDs to " + ChannelLimits.UnsettledRequestCount
                + ". The session retains all request evidence.");
        }
        return calls.TakeLast(ChannelLimits.UnsettledRequestCount).Select(call => call.RequestId).ToArray();
    }
    internal async Task<JsonNode?> ReadForSettlement(string operation, JsonObject arguments, CancellationToken token)
    {
        using var scope = FoundationWorkerRequest.Use(Guid.NewGuid().ToString("N"), operation);
        return (await CallCore(operation, arguments, false, true, token).ConfigureAwait(false)).Result;
    }
    private void SettlementRunning(JsonObject running)
        => throw new TimeoutException("The optional settlement read exceeded its wait budget.");
    private void RetainSettlementDrain(Task<string> reply)
    {
        lock (stateSync) settlementDrain = reply;
        RetainRecoveryDrain(reply);
    }

    internal static BindingChange BindingChangeFor(string operation, JsonObject arguments)
    {
        if (IsSecondaryProjectOperation(operation, arguments)) return BindingChange.None;
        var dryRun = arguments["dryRun"]?.GetValue<bool>() ?? true;
        var request = arguments["request"] as JsonObject;
        bool rebinds = operation switch
        {
            "project-lifecycle.ArchiveSaveProjectCopy" => !dryRun,
            "project-lifecycle.ConnectIsolatedPortal" => true,
            "project-lifecycle.RetrieveProjectArchive" => (bool?)request?["DryRun"] == false,
            "project-lifecycle.ExecuteMultiuserSession" => (string?)request?["Action"] == "commit"
                && (bool?)request?["DryRun"] == false,
            "project-lifecycle.ExecuteProjectScaffoldPrimitive" => (string?)request?["Kind"] is "connect" or "createProject",
            _ => false
        };
        if (rebinds) return BindingChange.MayAdvance;
        return operation is "Attach" or "BindProject" || (!dryRun && operation is "OpenProject" or "CreateProject" or "CloseProject")
            ? BindingChange.Advance : operation == "Disconnect" ? BindingChange.MayAdvance : BindingChange.None;
    }
}
