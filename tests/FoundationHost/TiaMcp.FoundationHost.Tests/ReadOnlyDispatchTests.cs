extern alias toolpipeline;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using TiaMcp.FoundationHost;
using TiaOpenness.Shared;
using Xunit;
using Fixture = BatchSoftwarePathTests.Fixture;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;
using Journal = toolpipeline::TiaMcpServer.ModelContextProtocol.InvocationJournal;
using Services = toolpipeline::TiaMcpServer.Siemens.Services;

[Collection(BundleSelectionCollection.Name)]
public sealed class ReadOnlyDispatchTests
{
    [Fact]
    public async Task PlcSimAdvanced_reads_and_previews_only_send_the_nested_simulator_request()
    {
        using var fixture = new Fixture("21");
        const string operation = "runtime-channels.ExecutePlcSimAdvanced";
        fixture.Reply(operation, CatalogWorkerReplies.Create(operation, new(), "21", "fixture.ap21")!);
        var dispatch = new PortedToolContract.WorkerDispatch(fixture.Worker, CancellationToken.None);
        var simulator = new Services.PlcSimAdvancedPortService(dispatch.Call);
        var host = FoundationHostPorts.CreateServices(fixture.Worker, "21", () => new(), null);
        const string values = """[{"name":"MCP_SimDB.Start","value":true}]""";
        string scenario = JsonNode.Parse(PlcTestLibraryTests.Scenario)!["scenario"]!.ToJsonString();
        using var journal = Journal.BeginNativeCallScope();
        await host.ReadSimulatorInstances(CancellationToken.None);
        simulator.ReadPlcSimAdvancedInstances();
        simulator.ReadPlcSimAdvancedTags("CPU");
        foreach (string action in new[] { "register", "powerOn", "run", "stop", "powerOff", "memoryReset", "unregister" })
            simulator.ManagePlcSimAdvancedInstance("CPU", action);
        simulator.WritePlcSimAdvancedTags("CPU", values, confirmWrite: true);
        simulator.RunPlcSimAdvancedTestScenario(scenario, confirmRun: true);
        simulator.ManagePlcSimAdvancedInstance("CPU", "run", dryRun: false);
        simulator.WritePlcSimAdvancedTags("CPU", values, dryRun: false);
        simulator.RunPlcSimAdvancedTestScenario(scenario, dryRun: false);
        Assert.False(journal.NativeCallIssued);
        Assert.False(dispatch.MayHaveChanged);

        void Applied(Action apply)
        {
            using var write = Journal.BeginNativeCallScope();
            apply();
            Assert.True(write.NativeCallIssued);
            Assert.True(dispatch.MayHaveChanged);
        }
        Applied(() => simulator.ManagePlcSimAdvancedInstance("CPU", "run", confirmInstanceChange: true, dryRun: false));
        Applied(() => simulator.WritePlcSimAdvancedTags("CPU", values, confirmWrite: true, dryRun: false));
        Applied(() => simulator.RunPlcSimAdvancedTestScenario(scenario, confirmRun: true, dryRun: false));
        Assert.Equal(18, fixture.Calls.Length);
        Assert.All(fixture.Calls, call => {
            Assert.Equal("adapter." + operation, (string?)call["method"]);
            Assert.Equal("request", Assert.Single(call["arguments"]!.AsObject()).Key);
        });
    }

    [Theory]
    [InlineData("read", false, false)]
    [InlineData("listServerProjects", false, false)]
    [InlineData("readLockState", false, false)]
    [InlineData("listLocalSessions", false, false)]
    [InlineData("connectServer", true, false)]
    [InlineData("disconnectServer", true, false)]
    [InlineData("commit", true, false)]
    [InlineData("commit", false, true)]
    public void Multiuser_reads_remain_reads_with_an_explicit_dryRun_false(string action, bool dryRun, bool writes)
    {
        using var fixture = new Fixture("21");
        var dispatch = new PortedToolContract.WorkerDispatch(fixture.Worker, CancellationToken.None);
        var service = new Services.ProjectLifecyclePortService(dispatch.Call, () => true, () => "fixture.ap21");
        using var journal = Journal.BeginNativeCallScope();
        service.ManageMultiuserSession(action, "server", "project", "Https", "localhost", 443, "fixture", 0, 100, confirmChange: writes, dryRun: dryRun);
        Assert.Equal(writes, journal.NativeCallIssued);
        Assert.Equal(writes, dispatch.MayHaveChanged);
        const string operation = "project-lifecycle.ExecuteMultiuserSession";
        Assert.Equal(writes ? new[] { operation, "ReadState" } : new[] { operation }, fixture.Methods);
        var wire = fixture.Calls[0]["arguments"]!.AsObject();
        Assert.Equal("request", Assert.Single(wire).Key);
        Assert.Equal(dryRun, (bool?)wire["request"]?["DryRun"]);
        Assert.Equal(action, (string?)wire["request"]?["Action"]);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void RetrieveProjectArchive_records_only_an_executed_retrieval(bool dryRun)
    {
        using var fixture = new Fixture("15.1");
        var dispatch = new PortedToolContract.WorkerDispatch(fixture.Worker, CancellationToken.None);
        var service = new Services.ProjectLifecyclePortService(dispatch.Call, () => false, () => "");
        using var journal = Journal.BeginNativeCallScope();
        service.RetrieveProjectArchive(Path.Combine(fixture.Root, "fixture.zap15_1"), Path.Combine(fixture.Root, "retrieved"), false, dryRun);
        Assert.Equal(!dryRun, journal.NativeCallIssued);
        Assert.Equal(!dryRun, dispatch.MayHaveChanged);
        const string operation = "project-lifecycle.RetrieveProjectArchive";
        Assert.Equal(dryRun ? new[] { operation } : new[] { operation, "ReadState" }, fixture.Methods);
        var wire = fixture.Calls[0]["arguments"]!.AsObject();
        Assert.Equal("request", Assert.Single(wire).Key);
        Assert.Equal(dryRun, (bool?)wire["request"]?["DryRun"]);
    }

    [Fact]
    public async Task CrossReference_analysis_drains_a_timed_out_export_without_recording_a_native_write()
    {
        using var fixture = new Fixture("21", gateExport: true);
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        using var journal = Journal.BeginNativeCallScope();
        var pending = fixture.Invoke("AnalyzePlcCrossReferences", new JsonObject { ["softwarePath"] = "PLC" });
        try
        {
            while (fixture.Worker.Running == null)
            {
                if (pending.IsCompleted) Assert.Fail("The export returned before its wait budget expired.");
                await Task.Delay(10, deadline.Token);
            }
            Assert.False(journal.NativeCallIssued);
            Assert.Empty(fixture.Worker.Unsettled.Snapshot());
        }
        finally { File.WriteAllText(Path.Combine(fixture.Root, "release"), ""); }
        var body = await pending.WaitAsync(deadline.Token);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.Equal("Main", (string?)body["data"]?["analysis"]?["rows"]?[0]?["name"]);
        Assert.Equal(new[] { "ReadSoftwareInfo", "ExportBlocks", "ExportBlocks" }, fixture.Methods);
        var apply = fixture.Calls.Last()["arguments"]!.AsObject();
        Assert.False((bool?)apply["dryRun"]);
        Assert.True((bool?)apply["confirm"]);
        Assert.False(journal.NativeCallIssued);
        Assert.Empty(fixture.Worker.Unsettled.Snapshot());

        // An ordinary export of the same blocks to the same directory is still a write dispatch.
        await fixture.Worker.Call("ExportBlocks", apply, CancellationToken.None);
        Assert.True(journal.NativeCallIssued);
    }

    [Fact]
    public async Task CrossReference_analysis_rejects_a_redirected_destination_before_applying_the_export()
    {
        using var fixture = new Fixture("21");
        using var journal = Journal.BeginNativeCallScope();
        var worker = new RedirectedExport(fixture);
        await Assert.ThrowsAsync<IOException>(() => PlcCrossReferenceAnalysis.Run(worker, new JsonObject {
            ["softwarePath"] = "devices/Station/PLC", ["groupPath"] = "", ["recursive"] = true, ["maxBlocks"] = 1 }, CancellationToken.None));
        Assert.Equal(new[] { "ExportBlocks" }, fixture.Methods);
        Assert.True((bool?)fixture.Calls[0]["arguments"]?["dryRun"]);
        Assert.False(journal.NativeCallIssued);
    }

    private sealed class RedirectedExport(Fixture fixture) : IFoundationWorker
    {
        public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
        {
            if ((bool?)arguments["dryRun"] == false) arguments["exportPath"] = fixture.Root;
            return fixture.Worker.Call(operation, arguments, token);
        }
        public void Dispose() { }
    }

    [Theory]
    [InlineData("ManagePlcSimAdvancedInstance")]
    [InlineData("WritePlcSimAdvancedTags")]
    [InlineData("RunPlcSimAdvancedTestScenario")]
    [InlineData("ManageMultiuserSession")]
    [InlineData("RetrieveProjectArchive")]
    [InlineData("RestartOpennessWorker")]
    public async Task CatalogExample_call_journal_and_approval_follow_the_requested_action(string name)
    {
        using var fixture = new CatalogCallHarness("21");
        var tool = fixture.Tools.Single(t => t.ProtocolTool.Name == name);
        var rows = new List<string>();
        var previous = Host.ApprovalWaitOverrideForTests;
        int approvals = 0;
        Host.ApprovalWaitOverrideForTests = (card, _, _) => {
            approvals++;
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        };
        TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(rows.Add);
        Journal.ConfigureOutput(rows.Add);
        try
        {
            await foreach (var (operation, args) in fixture.Bind(tool))
            {
                if (operation != "(default)") continue;
                if (name == "ManageMultiuserSession") { args["action"] = "read"; args["dryRun"] = false; }
                var result = await fixture.CheckExample(tool, args);
                Assert.Null(result.Problem);
                Assert.Equal(0, approvals);
                var calls = rows.Select(row => JsonNode.Parse(row)!)
                    .Where(row => (int?)row["callProjection"] == 1 && (string?)row["tool"] == name).ToArray();
                Assert.Equal(new[] { "BEFORE", "RETURNED" }, calls.Select(row => (string?)row["phase"]));
                Assert.All(calls, row => Assert.False((bool?)row["isWrite"]));
                return;
            }
            Assert.Fail("Default catalog example missing.");
        }
        finally
        {
            Journal.ConfigureOutput(null);
            TiaMcpServer.ModelContextProtocol.InvocationJournal.ConfigureOutput(null);
            Host.ApprovalWaitOverrideForTests = previous;
        }
    }
}
