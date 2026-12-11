using System.Text.Json.Nodes;
using TiaMcp.FoundationHost;
using TiaMcp.PlcWorker;
using TiaMcp.WorkerChannel;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// ISSUE-29: the user closes the bound project in the TIA UI. The worker refuses the first project call with condition project-closed
// and keeps its binding inside that call; the host releases it with one declared epoch advance and returns PROJECT_NOT_BOUND.
[Collection(WorkerDataDirectoryCollection.Name)]
public sealed class ProjectClosedReleaseTests
{
    private const string ClosedMessage =
        "The bound project was closed in TIA Portal. The binding was released; call AttachOpenProject (or OpenProject) to continue.";

    public static IEnumerable<object[]> ReleasesAndSessions()
    {
        foreach (string release in new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" })
        foreach (bool shared in new[] { false, true })
            yield return new object[] { release, shared };
    }

    [Fact]
    public void Release_closed_project_is_a_declared_epoch_advance_and_a_worker_write_operation()
    {
        Assert.Equal(BindingChange.Advance, WorkerClient.BindingChangeFor("ReleaseClosedProject", new JsonObject()));
        Assert.Contains("ReleaseClosedProject", WorkerOperations.Names);
        Assert.DoesNotContain("UnbindProject", WorkerOperations.Names);
        Assert.False(WorkerOperations.IsReadOnly("ReleaseClosedProject"));
        Assert.True(WorkerOperations.RequiresPortal("ReleaseClosedProject"));
    }

    [Theory, MemberData(nameof(ReleasesAndSessions))]
    public async Task A_project_closed_refusal_releases_the_binding_once_and_keeps_the_session(string release, bool shared)
    {
        using var worker = await Bound(release, shared);
        long epoch = Epoch(worker);
        await worker.Call("FixtureCloseProjectInTia", new(), CancellationToken.None);
        var error = await Assert.ThrowsAsync<WorkerOperationException>(() => worker.Call("ReadBlocks", new(), CancellationToken.None));
        Assert.Equal("rejected-before-operation", error.Outcome);
        Assert.Equal("project-closed", error.Condition);
        Assert.Equal(ClosedMessage, error.Message);
        Assert.False(worker.Faulted);
        Assert.Equal(epoch + 1, Epoch(worker));
        Assert.Equal("1", (string?)(await worker.Call("FixtureReleaseCount", new(), CancellationToken.None))?.ToJsonString());
        var binding = worker.OperatorSnapshot()["binding"]!;
        Assert.NotNull(binding["processId"]);
        Assert.Null(binding["projectFile"]);
        var session = SharedSessionState.For(worker).RuntimeData(release);
        Assert.True((bool?)session["isAttached"]);
        Assert.Null(session["projectFile"]);
        var body = FoundationV4Result.Failure(release, "ListDriveObjects", "fixture", true, false, null, error).StructuredContent!;
        Assert.Equal("PROJECT_NOT_BOUND", (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        // The channel was not poisoned: the next calls are accepted, and the reopened project binds again.
        await worker.Call("ReadState", new(), CancellationToken.None);
        string suffix = TiaMcp.Adapters.PlcLifecyclePolicy.FileSuffix(release);
        await worker.Call("BindProject", new() { ["projectName"] = "Closed",
            ["expectedProjectFile"] = Path.Combine(AppContext.BaseDirectory, "Closed.ap" + suffix) }, CancellationToken.None);
        Assert.Equal(epoch + 2, Epoch(worker));
        Assert.False(worker.Faulted);
    }

    [Theory, MemberData(nameof(ReleasesAndSessions))]
    public async Task A_write_interrupted_by_the_close_stays_unknown_and_releases_nothing(string release, bool shared)
    {
        using var worker = await Bound(release, shared);
        long epoch = Epoch(worker);
        await worker.Call("FixtureCloseProjectInTia", new(), CancellationToken.None);
        var error = await Assert.ThrowsAsync<WorkerOperationException>(() =>
            worker.Call("FixtureClosedDuringWrite", new() { ["dryRun"] = false }, CancellationToken.None));
        Assert.Equal("unknown", error.Outcome);
        Assert.True((bool?)JsonNode.Parse(error.EvidenceJson!)?["projectClosed"]);
        Assert.StartsWith("The bound project was closed in TIA Portal during this write", error.Message);
        Assert.Equal(epoch, Epoch(worker));
        Assert.NotNull(worker.OperatorSnapshot()["binding"]?["projectFile"]);
    }

    private static long Epoch(WorkerClient worker) => (long)worker.OperatorSnapshot()["binding"]!["bindingEpoch"]!;

    private static async Task<WorkerClient> Bound(string release, bool shared)
    {
        string fixture = TiaMcp.Engine.Tests.Shared.TestPaths.WorkerFixture(
            "TiaMcp.PlcWorker.FaultFixture", "TiaMcp.PlcWorker.FaultFixture.exe", "net48");
        TiaMcp.Engine.Tests.Shared.TestPaths.WriteFixtureFile(
            Path.Combine(Path.GetDirectoryName(fixture)!, "TiaMcp.Adapter." + release + ".dll"), "offline fixture identity");
        var worker = new WorkerClient(release, fixture, Path.GetDirectoryName(fixture)!, true) { Bundled = false, SharedSession = shared };
        await worker.Call("Attach", new() { ["processId"] = Environment.ProcessId }, CancellationToken.None);
        string suffix = TiaMcp.Adapters.PlcLifecyclePolicy.FileSuffix(release);
        await worker.Call("BindProject", new() { ["projectName"] = "Closed",
            ["expectedProjectFile"] = Path.Combine(AppContext.BaseDirectory, "Closed.ap" + suffix) }, CancellationToken.None);
        return worker;
    }
}
