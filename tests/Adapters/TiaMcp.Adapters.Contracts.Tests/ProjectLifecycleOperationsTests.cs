using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

// ARCH-4C-5: the project-lifecycle facade moved out of the engine; portal ownership stays session-owner state in the engine (plan Q1).
public sealed class ProjectLifecycleOperationsTests
{
    // ConnectIsolatedPortal (stand-in portal factory) records an owned, worker-started portal in the engine stand-in. The engine's
    // DisconnectCore (PlcFoundationEngine.cs) is not linked here, so this test feeds the recorded flags and process id to
    // PlcDisconnectState itself, as DisconnectCore does (pinned by ProjectLifecycleSources), and shows those flags select the
    // worker-started dispose exactly once.
    [Theory]
    [InlineData("14sp1"), InlineData("19"), InlineData("21")]
    public void Isolated_portal_is_owned_and_disconnect_disposes_it_once(string release)
    {
        var engine = new PlcFoundationEngine(release);
        engine.ProjectLifecycle.ProjectClearConnectError = () => { };
        Assert.False(engine.OwnsPortal);
        Assert.False(engine.WorkerStartedPortal);
        var reply = engine.ProjectLifecycle.ConnectIsolatedPortal();
        Assert.Equal(true, reply.Meta["verified"]);
        Assert.True(engine.OwnsPortal);
        Assert.True(engine.WorkerStartedPortal);
        Assert.NotNull(engine.ProjectLifecycle.ProjectPortal);
        Assert.Same(engine.SessionPortal, engine.ProjectLifecycle.ProjectPortal);
        int? processId = engine.ReadState().ProcessId;
        Assert.Equal(Environment.ProcessId, processId);
        var disconnect = new PlcDisconnectState();
        int disposes = 0;
        var first = disconnect.Execute(processId, engine.OwnsPortal, () => disposes++, false, engine.WorkerStartedPortal, false);
        var again = disconnect.Execute(processId, engine.OwnsPortal, () => disposes++, false, engine.WorkerStartedPortal, false);
        Assert.Equal(1, disposes);
        Assert.Same(first, again);
        Assert.Equal("worker-started-portal-dispose", first.Strategy);
        Assert.Equal("worker-started", first.LaunchMode);
    }

    // HostObserve "status" reads ReadProjectLifecycleBinding and "group" calls EnsureOpennessUserGroup (WorkerObservations.cs): both
    // return the host callback's value unchanged, and keep their refusal when the callback is missing.
    [Fact]
    public void Host_observe_status_and_group_return_the_host_callbacks_unchanged()
    {
        var engine = new PlcFoundationEngine("21");
        engine.ConfigureFixture();
        engine.ProjectLifecycle.ProjectConnectionCreated!(engine.Connection);
        engine.ProjectLifecycle.ProjectRetrieved!(engine.NewProject("ActualName"));
        var observed = JsonSerializer.SerializeToNode(engine.ProjectLifecycle.ReadProjectLifecycleBinding())!;
        var direct = JsonSerializer.SerializeToNode(engine.ProjectLifecycle.ProjectCachedBinding!())!;
        Assert.True(JsonNode.DeepEquals(direct, observed));
        Assert.Equal("ActualName", (string?)observed["identity"]?["projectName"]);
        int groups = 0;
        engine.ProjectLifecycle.ProjectEnsureGroup = () => ++groups == 1;
        Assert.True(engine.ProjectLifecycle.EnsureOpennessUserGroup());
        Assert.False(engine.ProjectLifecycle.EnsureOpennessUserGroup());
        Assert.Equal(2, groups);

        var bare = new PlcFoundationEngine("21");
        Assert.Equal("Cached project binding unavailable.",
            Assert.Throws<InvalidOperationException>(() => bare.ProjectLifecycle.ReadProjectLifecycleBinding()).Message);
        Assert.Equal("Openness group helper unavailable.",
            Assert.Throws<InvalidOperationException>(() => bare.ProjectLifecycle.EnsureOpennessUserGroup()).Message);
    }
}
