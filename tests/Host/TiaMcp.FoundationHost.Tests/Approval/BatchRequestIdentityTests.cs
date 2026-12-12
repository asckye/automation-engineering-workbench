using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Shared;
using Xunit;
using Host = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer;

// ApplyToolBatch through the registered MCP wrappers (audit, serialized call, version policy) and the real approval pipe client.
[Collection(BundleSelectionCollection.Name)]
public sealed class BatchRequestIdentityTests
{
    // Plain foundation-executed writes (not compatibility forwarders, which open their own audit around the target).
    private static readonly string[] Targets = { "DeleteHmiTag", "EnsureUnifiedHmiTag" };

    [Fact]
    public async Task Applied_batch_gives_each_foundation_write_its_own_request_id_and_approval()
    {
        using var scope = new BatchScope();
        using var approver = new GrantingApprovalServer(ApprovalPipe.CurrentName);
        var applied = await scope.Apply();
        var items = applied["data"]!["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        foreach (var item in items)
        {
            Assert.Null((string?)item!["result"]?["error"]?["details"]?["reason"]);
            Assert.True((bool?)item["result"]?["ok"], applied.ToJsonString());
        }
        Assert.True((bool?)applied["ok"], applied.ToJsonString());
        var ids = items.Select(item => (string)item!["result"]!["meta"]!["requestId"]!).ToArray();
        Assert.Equal(2, ids.Distinct().Count());
        Assert.Equal(ids, approver.Requests.ToArray());

        var rows = scope.Audit.Read().ToArray();
        string parent = Assert.Single(rows.Where(r => r.Tool == "ApplyToolBatch").Select(r => r.RequestId).Distinct());
        Assert.DoesNotContain(parent, ids);
        Assert.Equal(ids, rows.Where(r => Targets.Contains(r.Tool)).Select(r => r.RequestId).Distinct().ToArray());
        foreach (string id in ids)
            Assert.Equal(new[] { "request", "approval-granted", "start", "end" },
                rows.Where(r => r.RequestId == id && r.Event is "request" or "approval-granted" or "start" or "end").Select(r => r.Event).Distinct());
    }

    [Fact]
    public async Task An_expired_batch_item_approval_is_a_timeout_not_an_unavailable_workbench()
    {
        using var scope = new BatchScope();
        using var approver = new GrantingApprovalServer(ApprovalPipe.CurrentName);
        var previous = Host.ApprovalWaitOverrideForTests;
        // After the host stamps the confirmation window, the request expires before the client runs.
        Host.ApprovalWaitOverrideForTests = (pending, settings, token) => {
            pending.Deadline = DateTimeOffset.UtcNow.AddSeconds(-1);
            return ApprovalClient.Wait(pending, settings, token);
        };
        try
        {
            var applied = await scope.Apply();
            var first = applied["data"]!["items"]![0]!["result"]!;
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)first["error"]?["code"]);
            Assert.Equal("timeout", (string?)first["error"]?["details"]?["reason"]);
            Assert.Equal("not-started", (string?)first["meta"]?["execution"]);
            Assert.Empty(approver.Requests);
        }
        finally { Host.ApprovalWaitOverrideForTests = previous; }
    }

    [Fact]
    public async Task A_compatibility_forwarded_batch_item_audits_its_target_under_the_item_id_and_its_wrapper_apart()
    {
        const string forwarded = "ManagePlcExternalSources";
        using var scope = new BatchScope();
        using var approver = new GrantingApprovalServer(ApprovalPipe.CurrentName);
        var applied = await scope.Apply(forwarded);
        var item = Assert.Single(applied["data"]!["items"]!.AsArray())!["result"]!;
        Assert.True((bool?)item["ok"], applied.ToJsonString());
        string id = (string)item["meta"]!["requestId"]!;
        var rows = scope.Audit.Read().ToArray();
        string parent = Assert.Single(rows.Where(r => r.Tool == "ApplyToolBatch").Select(r => r.RequestId).Distinct());
        // The forwarded target audits the item once; the compatibility wrapper keeps its own record under another id.
        Assert.Single(rows.Where(r => r.Event == "end" && r.RequestId == id));
        Assert.Contains(rows, r => r.Event == "end" && r.Tool == forwarded && r.RequestId != id && r.RequestId != parent);
        Assert.Equal(new[] { id }, approver.Requests.ToArray());
    }

    private sealed class BatchScope : IDisposable
    {
        private readonly CatalogCallHarness fixture = new("21");
        private readonly IDisposable session;
        private readonly IDisposable log;
        private readonly string settingsPath;
        private readonly byte[]? settings;
        internal AuditLog Audit { get; }

        internal BatchScope()
        {
            session = fixture.EnterSession();
            settingsPath = ApprovalSettings.SettingsPath;
            settings = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
            new ApprovalSettings(true, 30).Save(settingsPath);
            Audit = new AuditLog(Path.Combine(fixture.Root, "batch-audit"));
            log = AuditInvocation.UseLog(Audit);
            foreach (string target in Targets) Assert.Equal("foundation", Host.CatalogView.Find(target)!.Execution);
        }

        internal async Task<JsonNode> Apply(params string[] targets)
        {
            var operations = new JsonArray();
            foreach (string target in targets.Length == 0 ? Targets : targets)
                await foreach (var (_, arguments) in fixture.Bind(Tool(target)))
                {
                    operations.Add(new JsonObject { ["name"] = target, ["arguments"] = arguments });
                    break;
                }
            var preview = await ToolHintOnceTests.Invoke(Tool("PreviewToolBatch"),
                new { expectedProject = Path.GetFileNameWithoutExtension(fixture.Worker.Project), operations });
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            return await ToolHintOnceTests.Invoke(Tool("ApplyToolBatch"), new { previewToken = (string)preview["data"]!["token"]! });
        }

        private ModelContextProtocol.Server.McpServerTool Tool(string name) => fixture.Tools.Single(t => t.ProtocolTool.Name == name);

        public void Dispose()
        {
            log.Dispose();
            if (settings == null) File.Delete(settingsPath);
            else File.WriteAllBytes(settingsPath, settings);
            session.Dispose();
            fixture.Dispose();
        }
    }

    // Grants every card it receives, like a Workbench user who approves each request; records the request ids in arrival order.
    private sealed class GrantingApprovalServer : IDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly Task loop;
        internal ConcurrentQueue<string> Requests { get; } = new();

        internal GrantingApprovalServer(string name) { loop = Task.Run(() => Serve(name)); }

        private async Task Serve(string name)
        {
            bool first = true;
            while (!stop.IsCancellationRequested)
            {
                System.IO.Pipes.NamedPipeServerStream? server = null;
                try
                {
                    server = ApprovalPipe.CreateServer(name, ApprovalPipe.CurrentSid, first);
                    first = false;
                    await server.WaitForConnectionAsync(stop.Token);
                    var frame = await ApprovalFrames.Read<PendingApproval>(server, stop.Token);
                    if (frame.Kind == "result") continue;
                    Requests.Enqueue(frame.RequestId);
                    await ApprovalFrames.Write(server, new ApprovalDecision { RequestId = frame.RequestId, PlanHash = frame.PlanHash,
                        ArgumentDigest = frame.ArgumentDigest, Decision = "granted" }, stop.Token);
                    // Keep this end open until the client has read the decision and closed its end.
                    _ = await server.ReadAsync(new byte[1], stop.Token);
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) { }
                finally { server?.Dispose(); }
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            loop.Wait(TimeSpan.FromSeconds(5));
            stop.Dispose();
        }
    }
}
