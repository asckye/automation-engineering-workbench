extern alias toolpipeline;
using System.Diagnostics;
using TiaOpenness.Shared;
using Xunit;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogExampleTests(Xunit.Abstractions.ITestOutputHelper output)
{
    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;
    private const string All = "14sp1 15.1 16 17 18 19 20 21";
    private sealed record Expected(string Releases, string Signature, string Reason)
    {
        internal bool On(string release) => Releases.Split(' ').Contains(release);
    }

    private static readonly Dictionary<string, int> MinimumWorkerCases = new() {
        ["14sp1"] = 392, ["15.1"] = 483, ["16"] = 564, ["17"] = 657,
        ["18"] = 759, ["19"] = 897, ["20"] = 932, ["21"] = 1011
    };
    private static readonly Dictionary<string, Expected> KnownExampleDefects = Defects();
    private static readonly Dictionary<string, Expected> OfflineHarnessLimits = new() {
        ["CheckProductUpdate/(default)"] = new(All, "RESOURCE_UNAVAILABLE delivery.json",
            "The offline fixture has no delivery bundle for the external update check."),
        ["SetDeviceItemChannel/(default)"] = new(All, "INVALID_ARGUMENT /attributes",
            "Selecting a writable channel attribute requires the target device's channel metadata.")
    };

    private static Dictionary<string, Expected> Defects()
    {
        var rows = new Dictionary<string, Expected>();
        void Add(Expected expected, string tool, params string[] operations)
        {
            foreach (var operation in operations) rows.Add(tool + "/" + operation, expected);
        }
        var simulation = new Expected(All, "NativeWrite runtime-channels.ExecutePlcSimAdvanced",
            "PLCSIM Advanced read and preview requests omit the outer dryRun flag checked at dispatch.");
        Add(simulation, "ManagePlcSimAdvancedInstance", "(default)", "register", "powerOn", "run", "stop", "powerOff", "memoryReset", "unregister");
        foreach (string tool in new[] { "GetPlcSimAdvancedTags", "ListPlcSimAdvancedInstances", "RunPlcSimAdvancedTestScenario", "WritePlcSimAdvancedTags" })
            Add(simulation, tool, "(default)");
        Add(new("17 18 19 20 21", "NativeWrite project-lifecycle.ExecuteMultiuserSession", "Multiuser reads and previews dispatch without an outer dryRun."),
            "ManageMultiuserSession", "(default)", "read", "listServerProjects", "readLockState", "listLocalSessions", "connectServer", "disconnectServer",
                "commit");
        Add(new("15.1 16 17 18 19 20 21", "NativeWrite project-lifecycle.RetrieveProjectArchive",
                    "Archive retrieval preview dispatches without an outer dryRun."),
            "RetrieveProjectArchive", "(default)");
        Add(new(All, "NativeWrite ExportBlocks", "Cross-reference analysis executes an export after the export preview."),
            "AnalyzePlcCrossReferences", "(default)");
        Add(new(All, "CONFIRMATION_REQUIRED", "The restart approval gate also intercepts confirmRestart=false."),
            "RestartOpennessWorker", "(default)");
        return rows;
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Maintained_examples_pass_the_real_wrapper(string release)
    {
        var watch = Stopwatch.StartNew();
        using var fixture = new CatalogCallHarness(release);
        var previousWait = Host.ApprovalWaitOverrideForTests;
        Host.ApprovalWaitOverrideForTests = (card, _, _) => Task.FromResult(new ApprovalOutcome(card, false, "denied"));
        try
        {
            var defects = new Dictionary<string, string>();
            var limits = new Dictionary<string, string>();
            var refusals = new Dictionary<string, int> { ["PRECONDITION_FAILED"] = 0, ["NOT_FOUND"] = 0, ["UNSUPPORTED_CAPABILITY"] = 0 };
            var failedReplies = new List<string>();
            var tracked = new HashSet<string>();
            int reached = 0, invoked = 0;
            foreach (var tool in fixture.Tools)
            {
                string name = tool.ProtocolTool.Name;
                await foreach (var (operation, args) in fixture.Bind(tool))
                {
                    var result = await fixture.CheckExample(tool, args);
                    invoked++;
                    if (result.ReachedWorker) reached++;
                    if (result.Code != null && refusals.ContainsKey(result.Code)) refusals[result.Code]++;
                    var key = name + "/" + operation;
                    if (result.Problem != null)
                    {
                        var findings = OfflineHarnessLimits.ContainsKey(key) ? limits : defects;
                        findings.Add(key, result.Signature);
                        output.WriteLine($"{key} [{result.Signature}] {result.Problem}");
                    }
                    if (result.BrokenFixture) failedReplies.Add(key + " " + result.Problem);
                    if (name == "RunOnlineMonitoringSafetySelfTest")
                    {
                        Assert.Null(result.Code);
                        Assert.Contains(fixture.Worker.Calls, call => call.Operation == "HostObserve" && (string?)call.Arguments["operation"] == "reflection");
                    }
                    if (name is "AnalyzePlcCrossReferences" or "ApplyUnifiedHmiTheme" && operation == "(default)")
                    {
                        tracked.Add(name);
                        output.WriteLine($"{key}: {result.Code ?? "ok"}, {string.Join(", ", fixture.Worker.Calls.Select(c => c.Operation))}. {result.Problem}");
                    }
                }
            }
            output.WriteLine($"{release}: {invoked} invoked, {reached} reached the worker in {watch.Elapsed.TotalSeconds:F2} s.");
            output.WriteLine($"TREND {release} accepted refusals: {string.Join(", ", refusals.Select(pair => $"{pair.Key}={pair.Value}"))}");
            Assert.Contains("AnalyzePlcCrossReferences", tracked);
            Assert.Equal(release is "19" or "20" or "21", tracked.Contains("ApplyUnifiedHmiTheme"));
            Assert.True(failedReplies.Count == 0, string.Join(Environment.NewLine, failedReplies));
            AssertExact(release, KnownExampleDefects, defects);
            AssertExact(release, OfflineHarnessLimits, limits);
            Assert.True(reached >= MinimumWorkerCases[release], $"{release}: {reached} reached the worker, expected at least {MinimumWorkerCases[release]}.");
        }
        finally { Host.ApprovalWaitOverrideForTests = previousWait; }
    }

    private void AssertExact(string release, Dictionary<string, Expected> known, Dictionary<string, string> actual)
    {
        var expected = known.Where(p => p.Value.On(release)).ToDictionary(p => p.Key, p => p.Value.Signature);
        foreach (var pair in known.Where(p => p.Value.On(release) && actual.GetValueOrDefault(p.Key) != p.Value.Signature))
            output.WriteLine($"{pair.Key}: expected {pair.Value.Signature} ({pair.Value.Reason}), observed {actual.GetValueOrDefault(pair.Key) ?? "none"}.");
        Assert.Equal(expected.OrderBy(p => p.Key, StringComparer.Ordinal), actual.OrderBy(p => p.Key, StringComparer.Ordinal));
    }
}
