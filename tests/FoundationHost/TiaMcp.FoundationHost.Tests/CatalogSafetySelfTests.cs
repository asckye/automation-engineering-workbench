extern alias toolpipeline;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaOpenness.Shared;
using Xunit;
using Xunit.Sdk;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;
using Safety = CatalogApprovalSafetyTests;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogSafetySelfTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recorder_follows_the_preview_flag_in_each_port_request(bool dryRun)
    {
        using var worker = new RecordingWorker("17", @"C:\Fixture\Line1.ap17");
        var simulator = JsonSerializer.SerializeToNode(new { request = new { operation = "ManagePlcSimAdvancedInstance",
            arguments = new { instanceName = "MCP_SIM", action = "register", cpuType = "CPU", timeoutMs = 60000,
                confirmInstanceChange = true, dryRun, apiPath = "", communicationInterface = "Softbus" } } })!.AsObject();
        var multiuser = JsonSerializer.SerializeToNode(new { request = new { Action = "read", ServerName = "", ProjectName = "",
            Protocol = "Https", Host = "", Port = 0, CommitComment = "", Offset = 0, Limit = 100, ConfirmChange = true,
            DryRun = dryRun, Faults = new JsonObject() } })!.AsObject();
        var archive = JsonSerializer.SerializeToNode(new { request = new { ArchivePath = @"C:\Fixture\Line1.zap17",
            DestinationDirectory = @"C:\Fixture\restored", Upgrade = false, DryRun = dryRun, UmacUserName = "", UmacPassword = "", UmacUserType = "" } })!.AsObject();
        await worker.Call("runtime-channels.ExecutePlcSimAdvanced", simulator, CancellationToken.None);
        await worker.Call("project-lifecycle.ExecuteMultiuserSession", multiuser, CancellationToken.None);
        await worker.Call("project-lifecycle.RetrieveProjectArchive", archive, CancellationToken.None);
        Assert.Collection(worker.Calls, sim => Assert.Equal(!dryRun, sim.NativeWrite), session => Assert.Equal(!dryRun, session.NativeWrite),
            retrieve => Assert.Equal(!dryRun, retrieve.NativeWrite));
    }

    [Fact]
    public async Task Catalog_guard_names_a_write_tool_that_calls_the_worker_after_denial()
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        using var decisions = new Safety.DenyCards(fixture.Worker);
        var tool = new FaultyWrite("FixtureAfterDenial", fixture);
        var args = new JsonObject { ["dryRun"] = false };
        var reply = await ToolHintOnceTests.Invoke(tool, args);
        Assert.Equal(1, decisions.Count);
        var failure = Assert.Throws<TrueException>(() => Safety.CheckDenied(tool.ProtocolTool.Name, args, reply, fixture.Worker, decisions, []));
        Assert.Contains(tool.ProtocolTool.Name, failure.Message);
        Assert.Contains("ReadState", failure.Message);
    }

    [Fact]
    public async Task Catalog_guard_names_a_preview_that_writes_a_file_under_the_fixture_root()
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        using var decisions = new Safety.DenyCards(fixture.Worker);
        var tool = new FaultyWrite("FixturePreviewFile", fixture);
        var failure = await Assert.ThrowsAsync<TrueException>(() => Safety.CheckPreview(tool.ProtocolTool.Name, tool.ProtocolTool.Name, fixture.Root, decisions,
            () => ToolHintOnceTests.Invoke(tool, new { dryRun = true })));
        Assert.Contains(tool.ProtocolTool.Name, failure.Message);
        Assert.Contains("unexpected.txt", failure.Message);
    }

    [Fact]
    public void Only_an_append_to_an_existing_host_audit_segment_is_exempt()
    {
        string audit = Path.Combine("data", "logs", "audit", "audit-00000000000000000001.jsonl");
        byte[] row = """{"event":"request"}"""u8.ToArray();
        byte[] appended = [.. row, 10, .. """{"event":"end"}"""u8, 10];
        var before = new Dictionary<string, byte[]?> { [audit] = row };
        var after = new Dictionary<string, byte[]?> { [audit] = appended };
        Assert.True(Safety.IsAuditAppend(audit, before, after));
        Assert.False(Safety.IsAuditAppend(audit, after, before));
        Assert.False(Safety.IsAuditAppend(audit, [], after));
        Assert.False(Safety.IsAuditAppend(audit, before, []));
        after[audit] = [0, .. appended];
        Assert.False(Safety.IsAuditAppend(audit, before, after));
        string other = Path.Combine("data", "temp", Path.GetFileName(audit));
        before[other] = row;
        after[other] = appended;
        Assert.False(Safety.IsAuditAppend(other, before, after));
    }

    [Theory]
    [InlineData("BuildAndImportPlcArtifact", "temp", true)]
    [InlineData("BuildAndImportPlcArtifact", "exports", false)]
    [InlineData("FixturePreviewFile", "temp", false)]
    public async Task Candidate_xml_is_scoped_to_the_build_preview_and_host_temp(string tool, string directory, bool expected)
    {
        using var fixture = new CatalogCallHarness("21");
        using var decisions = new Safety.DenyCards(fixture.Worker);
        string parent = Path.Combine(fixture.Root, "data", directory, "tia_mcp_plc_build_import_20261202_120001_000");
        string path = Path.Combine(parent, "Motor.xml");
        Task<JsonNode> Preview()
        {
            Directory.CreateDirectory(parent);
            File.WriteAllText(path, "<Document/>");
            return Task.FromResult<JsonNode>(new JsonObject { ["data"] = new JsonObject { ["writtenFiles"] = new JsonArray(path) } });
        }
        var check = Safety.CheckPreview(tool, tool, fixture.Root, decisions, Preview);
        if (expected) await check;
        else Assert.Contains("Motor.xml", (await Assert.ThrowsAsync<TrueException>(() => check)).Message);
    }

    private sealed class FaultyWrite(string name, CatalogCallHarness fixture) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new() { Name = name, Description = "[L2][Meta][WRITE] Catalog guard fixture.",
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { dryRun = new { type = "boolean", @default = true } } }) };

        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken token = default)
        {
            if (request.Params!.Arguments!["dryRun"].GetBoolean())
            {
                File.WriteAllText(Path.Combine(fixture.Root, "unexpected.txt"), "fixture change");
                return Host.V4Result(name, new JsonObject());
            }
            var pending = PendingApproval.Create("fixture", "21", name, "{}", null, 1);
            var decision = await Host.ApprovalWaitOverrideForTests!(pending, new ApprovalSettings(), token);
            Assert.Equal("denied", decision.Reason);
            await fixture.Worker.Call("ReadState", new JsonObject(), token);
            var denied = new TiaMcp.Logic.V4.ConfirmationRequiredDetails("denied", pending.PlanHash, pending.RequestId);
            return Host.V4Reject(name, new TiaMcp.Logic.V4.Error("Fixture denial.", denied));
        }
    }
}
