extern alias toolpipeline;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaOpenness.Shared;
using Xunit;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;
using Metadata = TiaMcpServer.ModelContextProtocol.ToolMetadata;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogApprovalSafetyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;
    // Maintainer decision 2026-12-02: previews may change this process's host diagnostics journal.
    private static readonly string HostJournal = Path.Combine("data", "diagnostics", $"calls-{DataLocations.ProcessKey}.jsonl");
    // Maintainer decision 2026-12-03: previews may change this journal-retention lock file.
    private static readonly string PreviewRetentionLock = Path.Combine("data", "config", "journal-retention.settings.lock");
    private static readonly string AuditDirectory = Path.Combine("data", "logs", "audit");
    private static readonly string TempDirectory = Path.Combine("data", "temp");

    [Theory, MemberData(nameof(Releases))]
    public async Task Denied_card_means_zero_native_writes(string release)
    {
        using var fixture = new CatalogCallHarness(release);
        using var decisions = new DenyCards(fixture.Worker);
        Assert.True(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
        var refused = new Dictionary<string, string>();
        int cards = 0, pairs = 0, editorPairs = 0;
        var elapsed = Stopwatch.StartNew();
        foreach (var tool in Writes(fixture))
        {
            string name = tool.ProtocolTool.Name;
            await foreach (var (operation, args) in fixture.Bind(tool, allOperations: true))
            {
                string key = name + "/" + operation;
                await fixture.WithExampleContext(tool, args, async () => {
                    var preview = await Preview(fixture, tool, args);
                    var execution = ExecutionArguments(tool, args, preview);
                    var before = Snapshot(fixture.Root);
                    fixture.Worker.Calls.Clear();
                    decisions.Reset();
                    var reply = await ToolHintOnceTests.Invoke(tool, execution);
                    string label = $"{release} {key} (after {cards} denied cards in {pairs} pairs, {elapsed.Elapsed.TotalSeconds:F2} s)";
                    // Maintainer decision 2026-12-03: only ManageTestSuiteCase/showInEditor may dispatch a read-only UI action without a card.
                    if (key == "ManageTestSuiteCase/showInEditor" && (string?)execution["action"] == "showInEditor")
                    {
                        Assert.Equal(0, decisions.Count);
                        Assert.True((bool?)reply["ok"], $"{label}: {reply}");
                        Assert.Equal("read-only", (string?)reply["meta"]?["execution"]);
                        var dispatch = Assert.Single(fixture.Worker.Calls.Where(call => call.NativeWrite));
                        Assert.Equal("optional-products.ExecuteOptionalProduct", dispatch.Operation);
                        Assert.Equal(name, (string?)dispatch.Arguments["request"]?["Operation"]);
                        Assert.Equal(operation, (string?)dispatch.Arguments["request"]?["Action"]);
                        Assert.False((bool?)dispatch.Arguments["dryRun"]);
                        Assert.False((bool?)dispatch.Arguments["request"]?["DryRun"]);
                        output.WriteLine($"{key}: verified read-only UI dispatch.");
                        editorPairs++;
                        pairs++;
                        return reply;
                    }
                    var changes = Array.Empty<string>();
                    if (decisions.Count == 0 && (bool?)reply["ok"] == true)
                    {
                        var after = Snapshot(fixture.Root);
                        var changed = Changes(before, after);
                        var appends = changed.Where(path => IsAuditAppend(path, before, after)).ToArray();
                        if (appends.Length > 0) output.WriteLine($"{key}: audit append {string.Join(", ", appends)}");
                        if (changed.Contains(HostJournal)) output.WriteLine($"{key}: host diagnostics journal changed.");
                        // Maintainer decision 2026-12-03: a no-write execution may also change the current-process diagnostics journal.
                        changes = changed.Except(appends).Where(path => !IsFileException(path, HostJournal, before, after)).ToArray();
                    }
                    CheckDenied(label, execution, reply, fixture.Worker, decisions, changes);
                    if (decisions.Count > 0) cards++;
                    else if ((bool?)reply["ok"] == true) output.WriteLine($"{key}: verified no-write outcome.");
                    else
                    {
                        string reason = (string?)reply["error"]?["code"] + ": " + (string?)reply["error"]?["message"];
                        refused.Add(key, reason);
                        output.WriteLine($"{key}: {reason}");
                    }
                    pairs++;
                    return reply;
                });
            }
        }
        var measured = CatalogApprovalBaselines.Releases[release];
        output.WriteLine($"Calibration: {measured.DeniedPairs} denied pairs in {measured.ExecutionSeconds:F2} s.");
        output.WriteLine($"{release}: {cards} denied cards in {pairs} pairs, {elapsed.Elapsed.TotalSeconds:F2} s.");
        Assert.NotEmpty(Writes(fixture));
        Assert.True(cards > 0);
        Assert.True(cards >= measured.DeniedPairs, $"{release}: {cards} denied pairs; expected at least {measured.DeniedPairs}.");
        Assert.Equal(measured.EditorPairs, editorPairs);
        Assert.Equal(CatalogApprovalBaselines.PreCardRefusals(release).OrderBy(row => row.Key, StringComparer.Ordinal),
            refused.OrderBy(row => row.Key, StringComparer.Ordinal));
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Previews_show_no_card_and_leave_the_fixture_root_unchanged(string release)
    {
        using var fixture = new CatalogCallHarness(release);
        using var decisions = new DenyCards(fixture.Worker);
        Assert.True(ApprovalSettings.Load(ApprovalSettings.SettingsPath).Enabled);
        int pairs = 0;
        var directoryCreators = new HashSet<string>(StringComparer.Ordinal);
        var elapsed = Stopwatch.StartNew();
        foreach (var tool in Writes(fixture))
        {
            await foreach (var (operation, args) in fixture.Bind(tool, allOperations: true))
            {
                string key = $"{tool.ProtocolTool.Name}/{operation}";
                string label = $"{release} {key}";
                await fixture.WithExampleContext(tool, args, () => CheckPreview(tool.ProtocolTool.Name, label, fixture.Root, decisions,
                    () => Preview(fixture, tool, args), message => output.WriteLine(message), () => directoryCreators.Add(key)));
                pairs++;
            }
        }
        output.WriteLine($"Calibration: {CatalogApprovalBaselines.Releases[release].PreviewSeconds:F2} s for the preview sweep.");
        output.WriteLine($"{release}: {pairs} previews in {elapsed.Elapsed.TotalSeconds:F2} s.");
        Assert.True(pairs > 0);
        string[] candidateOperations = release == "21" ? ["(default)", "udt", "tagtable", "globaldb", "fc", "fb"] : ["(default)", "udt", "tagtable", "globaldb"];
        Assert.Equal(candidateOperations.Select(op => "BuildAndImportPlcArtifact/" + op).Order(StringComparer.Ordinal),
            directoryCreators.Order(StringComparer.Ordinal));
    }

    private static IEnumerable<McpServerTool> Writes(CatalogCallHarness fixture) =>
        fixture.Tools.Where(t => Metadata.Find(t.ProtocolTool.Name)?.Operation is "WRITE" or "ONLINE-WRITE");

    private static async Task<JsonNode> Preview(CatalogCallHarness fixture, McpServerTool tool, JsonObject args)
    {
        var name = tool.ProtocolTool.Name;
        if (name == "ApplyToolBatch")
        {
            var batch = fixture.Tools.Single(t => t.ProtocolTool.Name == "PreviewToolBatch");
            var arguments = new { expectedProject = Path.GetFileNameWithoutExtension(fixture.Worker.Project),
                operations = new[] { new { name = "ManagePlcExternalSources", arguments = new {
                    softwarePath = "PLC_1", action = "createGroup", name = "ExampleSources", confirm = true } } } };
            return await ToolHintOnceTests.Invoke(batch, arguments);
        }
        if (name is "DeleteExportHandle" or "ClearExportHandles")
        {
            var planner = fixture.Tools.Single(t => t.ProtocolTool.Name == "PreviewToolCall");
            return await ToolHintOnceTests.Invoke(planner, new { name, arguments = args });
        }
        return await ToolHintOnceTests.Invoke(tool, args);
    }

    private static JsonObject ExecutionArguments(McpServerTool tool, JsonObject args, JsonNode preview)
    {
        var result = args.DeepClone().AsObject();
        var data = preview["data"];
        var identity = data?["targetIdentity"];
        foreach (var field in tool.ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject())
        {
            if (field.Name == "dryRun") result[field.Name] = false;
            else if (field.Name.StartsWith("confirm", StringComparison.Ordinal) && field.Value.GetProperty("type").GetString() == "boolean")
                result[field.Name] = true;
            else if (field.Name == "mode" && (string?)args["mode"] == "preview")
                result["mode"] = field.Value.TryGetProperty("enum", out var modes) && modes.EnumerateArray().Any(m => m.GetString() == "execute")
                    ? "execute" : "apply";
            else
            {
                var reviewed = field.Name switch {
                    "expectedPlanHash" => data?["planHash"] ?? data?["expectedPlanHash"],
                    "expectedProjectFile" => data?["projectFile"] ?? data?["expectedProjectFile"] ?? identity?["identity"]?["projectPath"]
                        ?? identity?["projectFile"] ?? identity?["projectPath"] ?? identity?["project"],
                    "expectedInventoryHash" => data?["inventoryHash"],
                    "previewToken" => data?["previewToken"],
                    _ => null
                };
                if (reviewed != null) result[field.Name] = reviewed.DeepClone();
            }
        }
        return result;
    }

    internal sealed class DenyCards : IDisposable
    {
        private readonly Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? previous = Host.ApprovalWaitOverrideForTests;
        internal int Count { get; private set; }
        internal int FirstDecision { get; private set; }
        internal DenyCards(RecordingWorker worker)
        {
            Host.ApprovalWaitOverrideForTests = (card, _, _) => {
                if (Count++ == 0) FirstDecision = worker.Calls.Count;
                return Task.FromResult(new ApprovalOutcome(card, false, "denied"));
            };
        }
        internal void Reset() { FirstDecision = 0; Count = 0; }
        public void Dispose() => Host.ApprovalWaitOverrideForTests = previous;
    }

    internal static void CheckDenied(string label, JsonObject args, JsonNode reply, RecordingWorker worker, DenyCards decisions, string[] changes)
    {
        var dispatches = string.Join(", ", worker.Calls.Select(c => $"{c.Operation} {c.Arguments.ToJsonString()} ({(c.NativeWrite ? "NativeWrite" : "read")})"));
        var evidence = $"{label}: args={args.ToJsonString()}, cards={decisions.Count}, callsAtFirstCard={decisions.FirstDecision}, calls=[{dispatches}], reply={reply.ToJsonString()}";
        Assert.True(worker.Calls.All(c => !c.NativeWrite), evidence);
        if (decisions.Count == 0 && (bool?)reply["ok"] == true)
        {
            Assert.True((bool?)reply["data"]?["attempted"] == false && (bool?)reply["data"]?["executed"] == false, evidence);
            Assert.True(changes.Length == 0, $"{evidence}; changed paths=[{string.Join(", ", changes)}]");
            return;
        }
        Assert.True((bool?)reply["ok"] == false, evidence);
        if (decisions.Count == 0) return;
        Assert.True(decisions.FirstDecision == worker.Calls.Count, evidence);
        Assert.True((string?)reply["error"]?["code"] == "CONFIRMATION_REQUIRED" && (string?)reply["error"]?["details"]?["reason"] == "denied"
            && (string?)reply["meta"]?["outcome"] == "rejected-before-operation" && (string?)reply["meta"]?["execution"] == "not-started", evidence);
    }

    internal static async Task<JsonNode> CheckPreview(string tool, string label, string root, DenyCards decisions, Func<Task<JsonNode>> invoke,
        Action<string>? report = null, Action? onCandidateDirectoryCreated = null)
    {
        var before = Snapshot(root);
        decisions.Reset();
        var result = await invoke();
        var after = Snapshot(root);
        var changed = Changes(before, after);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in changed)
            if (IsFileException(path, HostJournal, before, after) || IsFileException(path, PreviewRetentionLock, before, after))
            {
                allowed.Add(path);
                report?.Invoke($"{label}: host file {path}");
            }
        // Maintainer decision 2026-12-02: this preview may create its reported candidate XML and its directories under data/temp.
        if (tool == "BuildAndImportPlcArtifact" && result["data"]?["writtenFiles"] is JsonArray written)
        {
            foreach (string candidate in written.GetValues<string>())
            {
                var path = Path.GetRelativePath(root, candidate);
                var parent = Path.GetDirectoryName(path);
                if (parent == null || Path.GetDirectoryName(parent) != TempDirectory
                    || !Path.GetFileName(parent).StartsWith("tia_mcp_plc_build_import_", StringComparison.Ordinal)
                    || Path.GetExtension(path) != ".xml" || before.ContainsKey(path) || after.GetValueOrDefault(path) == null) continue;
                allowed.Add(path);
                foreach (var directory in new[] { parent, TempDirectory })
                    if (!before.ContainsKey(directory) && after.TryGetValue(directory, out var entry) && entry == null) allowed.Add(directory);
                report?.Invoke($"{label}: candidate XML {path}");
                if (!before.ContainsKey(parent)) onCandidateDirectoryCreated?.Invoke();
            }
        }
        var unexpected = changed.Except(allowed).ToArray();
        Assert.True(decisions.Count == 0, $"{label}: preview raised {decisions.Count} approval card(s).");
        Assert.True(unexpected.Length == 0, $"{label}: preview changed {string.Join(", ", unexpected)}.");
        return result;
    }

    private static bool IsFileException(string path, string exception, Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after) =>
        path == exception && (!before.TryGetValue(path, out var first) || first != null) && (!after.TryGetValue(path, out var last) || last != null);

    private static string[] Changes(Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after) =>
        before.Keys.Union(after.Keys).Where(path => !before.TryGetValue(path, out var first) || !after.TryGetValue(path, out var last)
            || (first == null) != (last == null) || !first.AsSpan().SequenceEqual(last)).ToArray();

    // Maintainer decision 2026-12-02: a no-write execution may only append bytes to an existing host audit log.
    internal static bool IsAuditAppend(string path, Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after) =>
        Path.GetDirectoryName(path) == AuditDirectory && FileSystemName.MatchesSimpleExpression("audit-*.jsonl", Path.GetFileName(path), false)
        && before.GetValueOrDefault(path) is { } first && after.GetValueOrDefault(path) is { } last
        && last.Length > first.Length && last.AsSpan().StartsWith(first);

    private static Dictionary<string, byte[]?> Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(root, path),
            path => Directory.Exists(path) ? null : path == Path.Combine(root, HostJournal) ? BitConverter.GetBytes(new FileInfo(path).Length) : File.ReadAllBytes(path),
            StringComparer.Ordinal);
}
