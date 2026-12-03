extern alias toolpipeline;

using TiaMcp.Engine.Tests.Shared;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.FoundationHost;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4;
using TiaOpenness.Shared;
using McpServer = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;
using Xunit;

public sealed class ApprovalOperationTests
{
    [Theory, InlineData(null), InlineData(false), InlineData(true)]
    public void RestartOpennessWorker_requires_approval_only_for_a_confirmed_restart(bool? confirm)
    {
        var args = new JsonObject();
        if (confirm.HasValue) args["confirmRestart"] = confirm.Value;
        var candidate = HostBehavior.ApprovalWriteCandidate("RestartOpennessWorker", args, McpServer.IsWriteTool("RestartOpennessWorker"),
            hasDryRun: false, defaultPreview: false);
        Assert.Equal(confirm == true, candidate.HasValue);
    }

    [Theory, InlineData("true"), InlineData(1), InlineData(null)]
    public void RestartOpennessWorker_requires_offline_write_approval_for_non_boolean_confirmation(object? confirm)
    {
        var args = new JsonObject { ["confirmRestart"] = JsonSerializer.SerializeToNode(confirm) };
        var candidate = HostBehavior.ApprovalWriteCandidate("RestartOpennessWorker", args, McpServer.IsWriteTool("RestartOpennessWorker"),
            hasDryRun: false, defaultPreview: false);
        Assert.Equal(WriteApprovalOperation.OfflineWrite, candidate);
    }

    [Fact]
    public async Task Credential_on_a_read_without_dry_run_requires_approval_only()
    {
        var args = new JsonObject { ["password"] = "workbench:plc-admin" };
        var candidate = HostBehavior.ApprovalWriteCandidate("GetPlcWebVars", args, false, false, true);
        Assert.Equal(WriteApprovalOperation.WorkbenchCredential, candidate);
        Assert.True(HostBehavior.ApprovalRequired(false, "GetPlcWebVars", args, candidate));
        Assert.False(HostBehavior.ApprovalWrite("GetPlcWebVars", args, false, false, true));
        Assert.True(WriteApprovalOperation.WorkbenchCredential.AlwaysConfirmed());
        using var targets = new OnlineTargetSettingsScope(null);
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        int decisions = 0;
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var previousWait = McpServer.ApprovalWaitOverrideForTests;
        McpServer.ApprovalWaitOverrideForTests = (pending, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal("GetPlcWebVars", pending.Tool);
            Assert.Equal(new[] { "plc-admin" }, pending.CredentialReferences);
            decisions++;
            return Task.FromResult(new ApprovalOutcome(pending, false, "denied"));
        };
        using var session = fixture.EnterSession();
        var original = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        try
        {
            new ApprovalSettings(false, 30).Save(ApprovalSettings.SettingsPath);
            var input = new { host = "127.0.0.1:8443", username = "fixture", password = "workbench:plc-admin", vars = new[] { "Tag_1" } };
            foreach (string entry in new[] { "GetPlcWebVars", "CallTool" })
            {
                var call = entry == "CallTool" ? new { name = "GetPlcWebVars", arguments = input } : (object)input;
                var reply = (await fixture.Call(entry, call)).StructuredContent;
                Assert.Equal("CONFIRMATION_REQUIRED", (string?)reply?["error"]?["code"]);
                Assert.Equal("denied", (string?)reply?["error"]?["details"]?["reason"]);
            }
            Assert.Equal(2, decisions);
            Assert.Equal(0, channels.Calls);
            Assert.Equal(0, fixture.Worker.Calls);
        }
        finally { McpServer.ApprovalWaitOverrideForTests = previousWait; original.Save(ApprovalSettings.SettingsPath); }
        args["dryRun"] = true;
        Assert.Null(HostBehavior.ApprovalWriteCandidate("DownloadPlc", args, true, true, true));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Foundation_and_web_reads_wait_for_the_grant_then_refuse_dispatch(bool enabled)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var original = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        var previousWait = McpServer.ApprovalWaitOverrideForTests;
        try
        {
            new ApprovalSettings(enabled, 30).Save(ApprovalSettings.SettingsPath);
            var reads = new (string Tool, object Args)[] {
                ("GetPlcBlockFingerprints", new { softwarePath = "PLC", targetIpAddress = "127.0.0.1", password = "workbench:admin", dryRun = false }),
                ("GetPlcWebVars", new { host = "127.0.0.1:8443", username = "fixture", password = "workbench:admin", vars = new[] { "Tag_1" } }) };
            foreach (var read in reads)
                foreach (bool forwarded in new[] { false, true })
                {
                    var waiting = new TaskCompletionSource<PendingApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var decision = new TaskCompletionSource<ApprovalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
                    McpServer.ApprovalWaitOverrideForTests = (pending, settings, _) =>
                    {
                        Assert.True(settings.Enabled);
                        waiting.SetResult(pending);
                        return decision.Task.WaitAsync(TestDeadlines.Hang);
                    };
                    var call = Task.Run(() => fixture.Call(forwarded ? "CallTool" : read.Tool,
                        forwarded ? new { name = read.Tool, arguments = read.Args } : read.Args));
                    var first = await Task.WhenAny(call, waiting.Task).WaitAsync(TestDeadlines.Hang);
                    Assert.True(first == waiting.Task, first == call ? (await call).StructuredContent?.ToJsonString() : null);
                    var pending = await waiting.Task;
                    Assert.Equal(read.Tool, pending.Tool);
                    Assert.Equal(new[] { "admin" }, pending.CredentialReferences);
                    Assert.False(call.IsCompleted);
                    Assert.Equal(0, fixture.Worker.Calls);
                    Assert.Equal(0, channels.Calls);
                    decision.SetResult(new ApprovalOutcome(pending, false, null, credentials: new() { ["admin"] = "fixture-value" }));
                    AssertCredentialRefusal((await call).StructuredContent);
                    Assert.Equal(0, fixture.Worker.Calls);
                    Assert.Equal(0, channels.Calls);
                }
        }
        finally { McpServer.ApprovalWaitOverrideForTests = previousWait; original.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Adapted_foundation_dispatch_is_never_invoked_after_a_grant(bool enabled)
    {
        const string name = "ManageUmcUsers";
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        var declaration = PortedToolContract.Create(worker, "21").Single(tool => tool.ProtocolTool.Name == name).ProtocolTool;
        var dispatch = new CountingTool(declaration);
        int grants = 0;
        var boundary = new FoundationV4Tool(dispatch, "21", () => new ApprovalSettings(enabled), (card, settings, _) =>
        {
            Assert.True(settings.Enabled);
            Assert.Equal(new[] { "umc" }, card.CredentialReferences);
            grants++;
            return Task.FromResult(new ApprovalOutcome(card, false, null, credentials: new() { ["umc"] = "fixture-value" }));
        });
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", replacementTool: boundary);
        var result = await fixture.Call(name, new { action = "read", dryRun = false, serverPassword = "workbench:umc" });
        AssertCredentialRefusal(result.StructuredContent);
        Assert.Equal(1, grants);
        Assert.Equal(0, dispatch.Calls);
    }

    private sealed class CountingTool(Tool declaration) : McpServerTool
    {
        internal int Calls;
        public override Tool ProtocolTool => declaration;
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("A reference reached the Foundation implementation.");
        }
    }

    [Theory, InlineData("audit"), InlineData("approval"), InlineData("dryRun"), InlineData("precheck"), InlineData("protection"), InlineData("PreviewToolCall")]
    public async Task Foundation_refuses_references_in_previews_without_wait_or_dispatch(string context)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        int waits = 0;
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", approvalWait: (card, _, _) =>
        {
            waits++;
            return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        });
        using var session = fixture.EnterSession();
        using var audit = context == "audit" ? AuditInvocation.ReadOnlyPreview() : null;
        using var preview = context == "approval" ? McpServer.BeginReadOnlyApprovalPreview() : null;
        var args = new { softwarePath = "PLC", targetIpAddress = "127.0.0.1", password = "workbench:admin", dryRun = context == "dryRun" };
        var result = context switch {
            "precheck" => await fixture.Call("ManageUmcUsers", new { action = "read", serverPassword = "workbench:admin", dryRun = false }),
            "protection" => await fixture.Call("ManagePlcProtection", new { action = "changeMasterSecret", devicePath = new[] { "PLC" },
                password = "fixture-current", newPassword = "workbench:new", dryRun = false, confirmChange = true }),
            "PreviewToolCall" => await fixture.Call(context, new { name = "GetPlcBlockFingerprints", arguments = args }),
            _ => await fixture.Call("GetPlcBlockFingerprints", args)
        };
        AssertCredentialRefusal(result.StructuredContent);
        if (context is "precheck" or "protection")
            Assert.Contains(result.StructuredContent!["meta"]!["warnings"]!.AsArray(), warning => (string?)warning?["code"] == "APPROVAL_PRECHECK_REFUSED");
        Assert.Equal(0, waits);
        Assert.Equal(0, fixture.Worker.Calls);
        Assert.Equal(0, channels.Calls);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Web_channel_methods_refuse_references_before_opening_the_channel(bool dryRun)
    {
        using var channels = new RuntimeOnlineTargetAdmissionTests.ForbiddenChannels();
        var tools = new toolpipeline::TiaMcpServer.ModelContextProtocol.RuntimeChannelTools();
        const string address = "127.0.0.1:8443", password = "workbench:admin";
        var writes = new[] { new WriteValue("Tag", new NativeValue(JsonSerializer.SerializeToElement(1))) };
        AssertCredentialRefusal(tools.ReadPlcWebVarsV4(address, "fixture", password, ["Tag"]).StructuredContent);
        AssertCredentialRefusal(tools.ReadPlcWebDiagnosticsV4(address, "fixture", password).StructuredContent);
        AssertCredentialRefusal(tools.WritePlcWebVarsV4(address, "fixture", password, writes, confirmWrite: true, dryRun: dryRun).StructuredContent);
        AssertCredentialRefusal(tools.SetPlcWebOperatingModeV4(address, "fixture", password, "run", confirmModeChange: true, dryRun: dryRun).StructuredContent);
        Assert.Equal(0, channels.Calls);
    }

    private static void AssertCredentialRefusal(JsonNode? body)
    {
        Assert.Equal("PRECONDITION_FAILED", (string?)body?["error"]?["code"]);
        Assert.Equal("workbench-credential-substitution-unavailable", (string?)body?["error"]?["details"]?["condition"]);
        Assert.Equal("Workbench credential substitution is not available in this build.", (string?)body?["error"]?["message"]);
        Assert.Equal("rejected-before-operation", (string?)body?["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body?["meta"]?["execution"]);
    }

    [Fact]
    public void Every_settings_category_has_an_applied_call_and_the_expected_confirmation_policy()
    {
        using var actor = ActorScope.EnterCall("approval-scope-test");
        var covered = new HashSet<WriteApprovalOperation>();
        void Check(string tool, WriteApprovalOperation expected, bool always, JsonObject? args = null)
        {
            args ??= new JsonObject();
            args["dryRun"] = false;
            bool classifiedWrite = McpServer.IsWriteTool(tool);
            var candidate = HostBehavior.ApprovalWriteCandidate(tool, args, classifiedWrite, hasDryRun: true, defaultPreview: true);
            Assert.NotNull(candidate);
            Assert.Equal(expected, HostBehavior.AppliedWriteOperation(tool, args, candidate));
            Assert.Equal(always, HostBehavior.ApprovalRequired(false, tool, args, candidate));
            Assert.True(HostBehavior.ApprovalRequired(true, tool, args, candidate));
            covered.Add(expected);
        }

        Check("DeletePlcBlock", WriteApprovalOperation.OfflineWrite, false);
        Check("SaveProjectCopy", WriteApprovalOperation.SaveOrCloseProject, false);
        Check("CloseProject", WriteApprovalOperation.SaveOrCloseProject, false);
        Check("StageImportFiles", WriteApprovalOperation.ImportStaging, false);
        Check("SaveExportContent", WriteApprovalOperation.OutsideOutputFolder, false,
            new JsonObject { ["outputPath"] = Path.Combine(Path.GetTempPath(), "export.xml") });
        Check("ManagePlcGitRepository", WriteApprovalOperation.GitStageOrCommit, false, new JsonObject { ["action"] = "stage" });
        Check("GetEnvironmentDiagnostics", WriteApprovalOperation.EnvironmentRepair, false, new JsonObject { ["fix"] = true });
        Check("EnsureOpennessUserGroup", WriteApprovalOperation.OpennessGroupChange, false);
        Check("CompilePlcSoftware", WriteApprovalOperation.CompileWithSafetyPassword, false,
            new JsonObject { ["softwarePath"] = "devices/D/CPU", ["password"] = "safety-fixture" });
        Assert.Null(HostBehavior.ApprovalWriteCandidate("CompilePlcSoftware",
            new JsonObject { ["softwarePath"] = "devices/D/CPU", ["dryRun"] = false }, McpServer.IsWriteTool("CompilePlcSoftware"),
            hasDryRun: true, defaultPreview: true));
        Check("WritePlcSimAdvancedTags", WriteApprovalOperation.SimulatorWrite, false);
        Check("ManagePlcDataBlockSnapshot", WriteApprovalOperation.SnapshotReadExportOrCapture, false, new JsonObject { ["action"] = "createSnapshot" });
        Check("InvokeUnifiedOpenPipe", WriteApprovalOperation.OpenPipeRead, false,
            new JsonObject { ["request"] = new JsonObject { ["message"] = "BrowseTags", ["params"] = new JsonObject() } });
        Check("CloseProject", WriteApprovalOperation.DiscardOnClose, true, new JsonObject { ["discardChanges"] = true });
        Check("DownloadPlc", WriteApprovalOperation.WorkbenchCredential, true,
            new JsonObject { ["targetIpAddress"] = "192.168.0.10", ["password"] = "workbench:plc-admin" });
        Check("WritePlcWebVars", WriteApprovalOperation.OnlineWrite, true);
        Assert.Equal(Enum.GetValues<WriteApprovalOperation>(), covered.Order());
    }
}
