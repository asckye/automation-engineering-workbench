extern alias foundationhost;
extern alias toolpipeline;
using TiaMcp.Engine.Tests.Shared;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;

internal static class WorkerClientTests
{
    internal static async Task Run(Action<bool,string> Check)
    {
        using(var disabled=new WorkerClient("17","intentionally-nonexistent.exe","intentionally-nonexistent-api",false))
        {
            try { await disabled.Call("Attach",new JsonObject { ["processId"]=123 },CancellationToken.None); throw new Exception("Native default gate failed"); }
            catch(InvalidOperationException ex) { Check(ex.Message.StartsWith("Native calls are disabled"),"Discovery denies before any process/file access"); }
        }
        using(var bundled=new WorkerClient("17","intentionally-nonexistent.exe","intentionally-nonexistent-api",false))
        using(var fixture=new WorkerClient("17","intentionally-nonexistent.exe","intentionally-nonexistent-api",false) { Bundled=false })
        {
            var gated=FoundationTools.Create(bundled,"17").OfType<FoundationTool>().Where(t=>t.RequiresTia).ToArray();
            Check(gated.Length>0 && gated.All(t=>t.UsesProductionWorker),"Bundled worker tools keep the pre-dispatch readiness gate");
            Check(!FoundationTools.Create(fixture,"17").OfType<FoundationTool>().Any(t=>t.UsesProductionWorker),"An explicit --worker-exe fixture skips the bundled-worker readiness gate");
        }
    }
}

public sealed class WorkerDispatchTests
{
    [Xunit.Theory]
    [Xunit.InlineData(false)]
    [Xunit.InlineData(true)]
    public async Task Client_journals_the_served_tool_and_host_request_id(bool observed)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "TiaMcp.FoundationHost.Tests.exe");
        string release = "19";
        TiaMcp.Engine.Tests.Shared.TestPaths.WriteFixtureFile(Path.Combine(AppContext.BaseDirectory, "TiaMcp.Adapter." + release + ".dll"), "offline session fixture");
        var rows = new List<string>();
        using IFoundationWorker plc = new WorkerClient(release, exe, AppContext.BaseDirectory, true) { Bundled = false };
        TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(rows.Add);
        toolpipeline::TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(rows.Add);
        var previousBinding = TiaMcpServer.ModelContextProtocol.InvocationJournal.BindingSnapshot;
        var previousEngineBinding = toolpipeline::TiaMcpServer.ModelContextProtocol.InvocationJournal.BindingSnapshot;
        TiaMcpServer.ModelContextProtocol.InvocationJournal.BindingSnapshot = null;
        toolpipeline::TiaMcpServer.ModelContextProtocol.InvocationJournal.BindingSnapshot = null;
        try
        {
            using IDisposable request = observed
                ? TiaMcpServer.ModelContextProtocol.InvocationJournal.Observe("served-request", "GetSessionState", "host", release, false, () => "{}")
                : FoundationWorkerRequest.Use("served-request", "GetSessionState");
            var result = await plc.Call("FixtureCorrelation", new(), CancellationToken.None);
            Xunit.Assert.Equal("served-request", (string?)result!["id"]);
            Xunit.Assert.Equal("GetSessionState", (string?)result["tool"]);
            var dispatch = rows.Select(row => JsonNode.Parse(row)!).Where(row => (string?)row["tool"] == "worker:GetSessionState").ToArray();
            Xunit.Assert.Equal(new[] { "BEFORE", "RETURNED" }, dispatch.Select(row => (string?)row["phase"]));
            Xunit.Assert.All(dispatch, row => Xunit.Assert.Equal("served-request", (string?)row["id"]));
            rows.Clear();
            await Xunit.Assert.ThrowsAnyAsync<Exception>(() => plc.Call("Attach", new() { ["processId"] = 901 }, CancellationToken.None));
            dispatch = rows.Select(row => JsonNode.Parse(row)!).Where(row => (string?)row["tool"] == "worker:GetSessionState").ToArray();
            Xunit.Assert.Equal(new[] { "BEFORE", "THREW" }, dispatch.Select(row => (string?)row["phase"]));
            Xunit.Assert.All(dispatch, row => Xunit.Assert.Equal("served-request", (string?)row["id"]));
        }
        finally
        {
            TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(null);
            toolpipeline::TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(null);
            TiaMcpServer.ModelContextProtocol.InvocationJournal.BindingSnapshot = previousBinding;
            toolpipeline::TiaMcpServer.ModelContextProtocol.InvocationJournal.BindingSnapshot = previousEngineBinding;
        }
    }

    [Xunit.Fact]
    public async Task Worker_receives_the_newest_unsettled_request_ids_in_recorded_order()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "TiaMcp.FoundationHost.Tests.exe");
        TestPaths.WriteFixtureFile(Path.Combine(AppContext.BaseDirectory, "TiaMcp.Adapter.19.dll"), "offline session fixture");
        using var worker = new WorkerClient("19", exe, AppContext.BaseDirectory, true) { Bundled = false };
        int limit = TiaMcp.WorkerChannel.ChannelLimits.UnsettledRequestCount;
        var ids = Enumerable.Range(0, limit + 3).Select(i => $"pending-{i}").ToArray();
        foreach (var id in ids) worker.Unsettled.Record(id, "SaveProject", null, DateTimeOffset.UtcNow);
        var received = await worker.Call("FixtureUnsettledIds", new(), CancellationToken.None);
        Xunit.Assert.Equal(ids.Skip(3), received!.AsArray().Select(node => (string?)node));
        Xunit.Assert.Equal(ids, worker.Unsettled.Snapshot().Select(call => call.RequestId));
    }

    [Xunit.Theory]
    [Xunit.InlineData(true, 148)]
    [Xunit.InlineData(false, 163)]
    public async Task Net48_worker_checks_the_data_root_before_launch(bool selectedRoot, int maximum)
    {
        var previous = TiaOpenness.Shared.DataLocations.OverrideForTests.Value;
        string SetRoot(int length)
        {
            string drive = Path.GetPathRoot(AppContext.BaseDirectory)!;
            string fallbackFolder = Path.DirectorySeparatorChar + "TiaMcp";
            string directory = drive + new string('d', length - drive.Length - (selectedRoot ? 0 : fallbackFolder.Length));
            TiaOpenness.Shared.DataLocations.OverrideForTests.Value = TiaOpenness.Shared.DataLocations.Resolve(
                drive, selectedRoot ? directory : null!, directory, AppContext.BaseDirectory);
            return selectedRoot ? directory : directory + fallbackFolder;
        }
        try
        {
            using var worker = new WorkerClient("19", "intentionally-missing-worker.exe", AppContext.BaseDirectory, true);
            // At the limit validation passes and the existing missing-executable check runs.
            SetRoot(maximum);
            await Xunit.Assert.ThrowsAsync<FileNotFoundException>(() => worker.Call("ReadState", new(), CancellationToken.None));
            string overLimit = SetRoot(maximum + 1);
            var refusal = await Xunit.Assert.ThrowsAsync<TiaMcp.Adapters.Contracts.AdapterPreconditionException>(
                () => worker.Call("ReadState", new(), CancellationToken.None));
            Xunit.Assert.Contains(overLimit, refusal.Message);
            Xunit.Assert.Contains(maximum.ToString(System.Globalization.CultureInfo.InvariantCulture), refusal.Message);
            string reason = $"The net48 worker data root must be at most {maximum} characters, excluding a trailing separator. "
                + "Select a shorter absolute path with TIA_MCP_DATA_DIRECTORY. Current root: ";
            Xunit.Assert.Equal(reason + overLimit, refusal.Message);
            var reply = FoundationV4Result.Failure("19", "GetProjectInfo", "launch", false, false, null, refusal).StructuredContent!;
            Xunit.Assert.Equal("PRECONDITION_FAILED", (string?)reply["error"]?["code"]);
            Xunit.Assert.Equal("worker-data-root", (string?)reply["error"]?["details"]?["condition"]);
            Xunit.Assert.Equal(reason + "<path>", (string?)reply["error"]?["message"]);
            Xunit.Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
        }
        finally { TiaOpenness.Shared.DataLocations.OverrideForTests.Value = previous; }
    }

    [Xunit.Fact]
    public async Task Foundation_client_consumes_the_full_spill_and_removes_only_the_validated_file()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "TiaMcp.FoundationHost.Tests.exe");
        TiaMcp.Engine.Tests.Shared.TestPaths.WriteFixtureFile(Path.Combine(AppContext.BaseDirectory, "TiaMcp.Adapter.19.dll"), "offline session fixture");
        string directory = TiaOpenness.Shared.DataLocations.Current.WorkerSpillsDirectory;
        var before = Directory.GetFiles(directory).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        using var worker = new WorkerClient("19", exe, AppContext.BaseDirectory, true) { Bundled = false };
        var result = await worker.Call("FixtureSpill", new(), CancellationToken.None);
        Xunit.Assert.Equal(TiaMcp.WorkerChannel.ChannelLimits.ResponseBytes, ((string)result!["text"]!).Length);
        Xunit.Assert.Equal(before, Directory.GetFiles(directory).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        Xunit.Assert.False(worker.Faulted);
        Xunit.Assert.NotNull(await worker.Call("ReadState", new(), CancellationToken.None));
    }

    [Xunit.Theory]
    [Xunit.InlineData("14sp1")]
    [Xunit.InlineData("15.1")]
    [Xunit.InlineData("16")]
    [Xunit.InlineData("17")]
    [Xunit.InlineData("18")]
    [Xunit.InlineData("19")]
    [Xunit.InlineData("20")]
    [Xunit.InlineData("21")]
    public void Foundation_result_parking_retains_the_complete_response_and_small_results(string release)
    {
        using var worker = new WorkerClient(release, "unused", "unused", false) { SharedSession = false };
        using var sessionWorker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var context = new toolpipeline::TiaMcp.FoundationHost.EngineSessionContext(sessionWorker);
        using var exports = context.Exports;
        using var session = toolpipeline::TiaMcp.FoundationHost.EngineHostConfiguration.Enter(context);
        IFoundationWorkerResult parking = worker;
        var small = new CallToolResult { Content = new[] { new TextContentBlock { Text = "{}" } } };
        Xunit.Assert.Same(small, parking.ParkResult(small, "GetSessionState"));
        string text = "{\"large\":\"" + new string('x', TiaMcp.WorkerChannel.ChannelLimits.ResponseBytes) + "\"}";
        var large = new CallToolResult { Content = new[] { new TextContentBlock { Text = text } } };
        var result = parking.ParkResult(large, "GetSessionState");
        var body = JsonNode.Parse(((TextContentBlock)result.Content.Single()).Text)!;
        string id = (string)body["meta"]!["exportId"]!;
        Xunit.Assert.Equal(text, toolpipeline::TiaMcp.FoundationHost.SessionExportStore.Get(id)!.Content);
        Xunit.Assert.True(((TextContentBlock)result.Content.Single()).Text.Length < text.Length);
        Xunit.Assert.False(((IFoundationSessionWorker)worker).SharedSession);
    }

    // A launch refused inside the client's state lock must leave that lock free: the next call,
    // from another thread, enters it and is refused the same way instead of blocking.
    [Xunit.Theory, Xunit.InlineData("19"), Xunit.InlineData("21")]
    public async Task Failed_worker_launch_releases_the_state_lock_for_the_next_call(string release)
    {
        using var worker = new foundationhost::TiaMcp.FoundationHost.WorkerClient(release,
            Path.Combine(AppContext.BaseDirectory, "missing-launch-worker.exe"), AppContext.BaseDirectory, true) { Bundled = false };
        object sync = typeof(foundationhost::TiaMcp.FoundationHost.WorkerClient)
            .GetField("stateSync", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(worker)!;
        // The refusal happens before the first real await, on this thread.
        await Xunit.Assert.ThrowsAsync<FileNotFoundException>(() => worker.Call("ReadState", new JsonObject(), CancellationToken.None));
        bool taken = false;
        var probe = new Thread(() => { taken = Monitor.TryEnter(sync, TestDeadlines.Hang); if (taken) Monitor.Exit(sync); });
        probe.Start(); Xunit.Assert.True(probe.Join(TestDeadlines.Hang));
        Xunit.Assert.True(taken);
        Exception? second = null;
        var next = new Thread(() => {
            try { worker.Call("ReadState", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception error) { second = error; }
        });
        next.Start(); Xunit.Assert.True(next.Join(TestDeadlines.Hang));
        Xunit.Assert.IsType<FileNotFoundException>(second);
        Xunit.Assert.False(worker.Faulted);
    }

    // A request the worker client sent and then lost (unknown native outcome) is never reported as
    // a pre-operation rejection by the ported optional-package path, for reads as well as writes.
    [Xunit.Theory, Xunit.InlineData("ListTestSuiteCases", false), Xunit.InlineData("ExchangeTestSuiteCase", true)]
    public void Lost_worker_acknowledgement_maps_to_unknown_for_reads_and_writes(string tool, bool writes)
    {
        toolpipeline::TiaMcp.FoundationHost.EngineHostConfiguration.ReleaseKey = "21";
        var lost = new IOException("Worker exited; native outcome is unknown.");
        lost.Data["foundationRequestSent"] = true; lost.Data["workerOutcomeUnknown"] = true;
        var body = toolpipeline::TiaMcpServer.ModelContextProtocol.OptionalPackageContract.Run(tool, writes, () => throw lost).StructuredContent!;
        Xunit.Assert.Equal(writes ? "unknown" : "read-failed", (string?)body["meta"]?["outcome"]);
        Xunit.Assert.Equal(writes ? "unknown" : "read-only", (string?)body["meta"]?["execution"]);
        Xunit.Assert.Equal(writes, (string?)body["meta"]?["outcome"] == "unknown");
        Xunit.Assert.Equal(writes ? "OUTCOME_UNKNOWN" : "NATIVE_OPERATION_FAILED", (string?)body["error"]?["code"]);
        Xunit.Assert.Null(body["data"]?["operationNotStarted"]);
        // The same failure before the request was sent stays a pre-operation rejection.
        var unsent = new IOException("Worker exited before the request was sent.");
        unsent.Data["foundationRequestSent"] = false;
        var refused = toolpipeline::TiaMcpServer.ModelContextProtocol.OptionalPackageContract.Run(tool, writes, () => throw unsent).StructuredContent!;
        Xunit.Assert.Equal("rejected-before-operation", (string?)refused["meta"]?["outcome"]);
    }

    // A request over the worker frame is never sent; both the shared (FoundationV4Result) and the
    // ported (optional-package) mappings report LIMIT_EXCEEDED before operation.
    [Xunit.Fact]
    public async Task Over_frame_request_is_limit_exceeded_on_shared_and_ported_paths()
    {
        toolpipeline::TiaMcp.FoundationHost.EngineHostConfiguration.ReleaseKey = "21";
        using var worker = new foundationhost::TiaMcp.FoundationHost.WorkerClient("21",
            Path.Combine(AppContext.BaseDirectory, "missing-launch-worker.exe"), AppContext.BaseDirectory, true) { Bundled = false };
        var args = new JsonObject { ["softwarePath"] = "PLC", ["regexName"] = new string('x', TiaMcp.WorkerChannel.ChannelLimits.RequestBytes) };
        var error = await Xunit.Assert.ThrowsAsync<TiaMcp.WorkerChannel.ChannelLimitException>(() => worker.Call("ReadBlocks", args, CancellationToken.None));
        Xunit.Assert.Equal(false, error.Data["foundationRequestSent"]);
        Xunit.Assert.Equal(TiaMcp.WorkerChannel.ChannelLimits.RequestBytes, error.Data["workerLimitBytes"]);
        Xunit.Assert.False(worker.Faulted);
        var shared = foundationhost::TiaMcp.FoundationHost.FoundationV4Result.Failure("21", "ListPlcBlocks", "fixture", true, false, null, error).StructuredContent!;
        var ported = toolpipeline::TiaMcpServer.ModelContextProtocol.OptionalPackageContract.Run("ListTestSuiteCases", false, () => throw error).StructuredContent!;
        foreach (var body in new[] { shared, ported })
        {
            Xunit.Assert.Equal("LIMIT_EXCEEDED", (string?)body["error"]?["code"]);
            Xunit.Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
            Xunit.Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        }
    }
}
