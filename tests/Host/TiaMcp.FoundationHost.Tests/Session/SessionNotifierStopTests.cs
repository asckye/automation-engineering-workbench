using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol;
using TiaMcp.FoundationHost;
using TiaMcp.McpSdk;
using TiaMcp.Tests.Shared;
using Xunit;
using HostSession = TiaMcp.FoundationHost.HostSession;
using SdkMcpServer = global::ModelContextProtocol.Server.McpServer;

// GitHub issue 51: the AI client's notifier ends before its transport, also while an operator call keeps the session's resources.
public sealed class SessionNotifierStopTests
{
    public enum CallEnd { BeforeDispose, AfterDispose, AfterTransportRelease }

    [Theory, InlineData(CallEnd.BeforeDispose), InlineData(CallEnd.AfterDispose), InlineData(CallEnd.AfterTransportRelease)]
    public async Task A_workbench_call_reaches_the_ai_client_only_until_the_session_is_disposed(CallEnd end)
    {
        var fixture = new Fixture();
        await using var ai = new Client();
        await using var panel = new Client();
        fixture.Session.BindAi(ai.Server);
        await using var subscription = new SessionNotifications(fixture.Session, panel.Server, panel.Failures.Enqueue);
        var call = fixture.StartOperatorCall();
        if (end == CallEnd.BeforeDispose) await fixture.Finish(call);

        fixture.Session.Dispose();
        await ai.Transport.State(state => (string?)state["endReason"] == "session-ended");
        var sent = ai.Transport.States.ToArray();
        Assert.Equal("session-ended", (string?)sent[^1]["endReason"]);
        Assert.Equal(end != CallEnd.BeforeDispose, (bool?)sent[^1]["callInProgress"]);
        Assert.Equal(end == CallEnd.BeforeDispose ? 1 : 0, fixture.Disposals);
        if (end == CallEnd.AfterTransportRelease) ai.Transport.Release();
        if (end != CallEnd.BeforeDispose) await fixture.Finish(call);
        ai.Transport.Release();

        // The call's completion has returned, so every publication it started has been delivered or refused.
        Assert.Equal(1, fixture.Disposals);
        Assert.Equal(sent.Length, ai.Transport.States.Count);
        Assert.Equal(0, ai.Transport.Refused);
        await panel.Transport.State(state => (string?)state["endReason"] == "session-ended" && (bool?)state["callInProgress"] == false);
        Assert.Empty(panel.Failures);
    }

    [Fact]
    public async Task A_disposed_session_does_not_start_a_notifier_for_a_late_bind()
    {
        var fixture = new Fixture();
        await using var ai = new Client();
        var call = fixture.StartOperatorCall();
        fixture.Session.Dispose();
        fixture.Session.BindAi(ai.Server);
        await fixture.Finish(call);
        Assert.Empty(ai.Transport.States);
        Assert.Equal(1, fixture.Disposals);
    }

    // The late call finishes while Dispose still drains a client that does not read.
    [Fact]
    public async Task A_call_that_ends_during_the_drain_leaves_the_resources_to_dispose_and_releases_them_once()
    {
        var fixture = new Fixture();
        await using var ai = new Client();
        ai.Transport.Block();
        fixture.Session.BindAi(ai.Server);
        var call = fixture.StartOperatorCall();
        using var attachment = fixture.Session.AttachOperator();
        await ai.Transport.Entered.WaitAsync(TestDeadlines.Hang);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = fixture.Session.Closed.Register(closed.SetResult);
        var disposal = Task.Run(fixture.Session.Dispose);
        await closed.Task.WaitAsync(TestDeadlines.Hang);
        var finished = fixture.Finish(call);
        ai.Transport.Unblock();
        await Task.WhenAll(disposal, finished).WaitAsync(TestDeadlines.Hang);
        Assert.Equal(1, fixture.Disposals);
        Assert.Equal(0, ai.Transport.Refused);
    }

    [Fact]
    public async Task An_unexpected_notifier_failure_does_not_keep_the_resources()
    {
        var fixture = new Fixture();
        await using var ai = new Client();
        ai.Transport.Failure = new NotSupportedException("Unexpected send failure.");
        fixture.Session.BindAi(ai.Server);
        using var attachment = fixture.Session.AttachOperator();
        await ai.Transport.Entered.WaitAsync(TestDeadlines.Hang);
        Assert.Same(ai.Transport.Failure, Assert.Throws<NotSupportedException>(fixture.Session.Dispose));
        Assert.Equal(1, fixture.Disposals);
    }

    [Fact]
    public async Task Concurrent_stops_wait_for_the_same_drain()
    {
        await using var client = new Client();
        client.Transport.Block();
        var source = new Source();
        var notifications = new SessionNotifications(source, client.Server, client.Failures.Enqueue);
        source.Raise();
        await client.Transport.Entered.WaitAsync(TestDeadlines.Hang);
        using var together = new Barrier(4);
        var stops = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
        {
            together.SignalAndWait(TestDeadlines.Hang);
            return notifications.DisposeAsync().AsTask();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        var drains = await Task.WhenAll(stops).WaitAsync(TestDeadlines.Hang);
        Assert.All(drains, drain => Assert.Same(drains[0], drain));
        client.Transport.Unblock();
        await Task.WhenAll(drains).WaitAsync(TestDeadlines.Hang);
        await notifications.DisposeAsync();
        Assert.Equal(1, source.Unsubscribed);
        // The drain is bounded, so on a loaded machine the write can finish after it.
        await client.Transport.State(_ => true);
        Assert.Single(client.Transport.States);
        Assert.Empty(client.Failures);
    }

    // HostSession.Changed reads its handler list once; the notifier can stop before its turn.
    [Fact]
    public async Task A_handler_captured_before_the_stop_neither_sends_nor_throws()
    {
        await using var client = new Client();
        var source = new Source();
        var notifications = new SessionNotifications(source, client.Server, client.Failures.Enqueue);
        var captured = source.Handlers!;
        await notifications.DisposeAsync();
        Assert.Null(source.Handlers);
        client.Transport.Release();
        captured();
        Assert.Empty(client.Transport.States);
        Assert.Equal(0, client.Transport.Refused);
        Assert.Empty(client.Failures);
    }

    [Fact]
    public async Task A_send_that_fails_before_the_stop_is_still_reported()
    {
        await using var client = new Client();
        client.Transport.Release();
        var source = new Source();
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var notifications = new SessionNotifications(source, client.Server, reported.SetResult);
        source.Raise();
        Assert.IsType<ObjectDisposedException>(await reported.Task.WaitAsync(TestDeadlines.Hang));
    }

    private sealed class Fixture
    {
        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int disposals;
        internal int Disposals => Volatile.Read(ref disposals);
        internal HostSession Session { get; }
        internal Fixture()
            => Session = new HostSession("21", "fixture", false, [], [new HeldRead(gate.Task)], () => new(), () => Interlocked.Increment(ref disposals));
        internal Task StartOperatorCall()
        {
            var tool = Session.OperatorTools.Single();
            var call = tool.InvokeAsync(new RequestContext<CallToolRequestParams>(SdkRequests.NewDetached(), SdkRequests.JsonRpc("tools/call"),
                new() { Name = tool.ProtocolTool.Name })).AsTask();
            Assert.True((bool?)Session.Snapshot()["callInProgress"]);
            return call;
        }
        internal async Task Finish(Task call) { gate.TrySetResult(); await call.WaitAsync(TestDeadlines.Hang); }
    }

    // A worker read that ends only when the test lets it, whatever happens to its caller.
    private sealed class HeldRead(Task gate) : McpServerTool
    {
        public override IReadOnlyList<object> Metadata => [];
        public override Tool ProtocolTool { get; } = new() { Name = "HeldRead" };
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        { await gate.ConfigureAwait(false); return new CallToolResult(); }
    }

    private sealed class Client : IAsyncDisposable
    {
        internal RecordingTransport Transport { get; } = new();
        internal SdkMcpServer Server { get; }
        internal ConcurrentQueue<Exception> Failures { get; } = new();
        internal Client() => Server = SdkMcpServer.Create(Transport, new McpServerOptions());
        public async ValueTask DisposeAsync() { Transport.Unblock(); await Server.DisposeAsync(); }
    }

    private sealed class RecordingTransport : ITransport
    {
        private readonly Channel<JsonRpcMessage> incoming = Channel.CreateUnbounded<JsonRpcMessage>();
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? blocked;
        private volatile bool released;
        private int refused;
        internal ConcurrentQueue<JsonObject> States { get; } = new();
        internal int Refused => Volatile.Read(ref refused);
        internal Exception? Failure { get; set; }
        internal Task Entered => entered.Task;
        public string? SessionId => null;
        public ChannelReader<JsonRpcMessage> MessageReader => incoming.Reader;
        internal void Block() => blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Unblock() => blocked?.TrySetResult();
        internal void Release() => released = true;
        public async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        {
            if (released) { Interlocked.Increment(ref refused); throw new ObjectDisposedException(nameof(RecordingTransport)); }
            entered.TrySetResult();
            if (Failure != null) throw Failure;
            // As a stdio frame: a write that has started ignores cancellation.
            if (blocked is { } gate) await gate.Task.ConfigureAwait(false);
            var notification = Assert.IsType<JsonRpcNotification>(message);
            Assert.Equal(OperatorProtocol.SessionStateNotification, notification.Method);
            States.Enqueue(notification.Params!.DeepClone().AsObject());
        }
        internal async Task State(Func<JsonObject, bool> predicate)
        {
            using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
            while (!States.Any(predicate)) await Task.Delay(5, deadline.Token);
        }
        public ValueTask DisposeAsync() { released = true; incoming.Writer.TryComplete(); return default; }
    }

    private sealed class Source : IHostSession
    {
        internal Action? Handlers { get; private set; }
        internal int Unsubscribed;
        internal void Raise() => Handlers?.Invoke();
        public string SessionKey => "fixture";
        public string Instructions => "";
        public bool OperatorOwned => false;
        public CancellationToken Closed => default;
        public IReadOnlyList<McpServerTool> Tools => [];
        public IReadOnlyList<McpServerTool> OperatorTools => [];
        public JsonObject Snapshot() => new();
        public event Action? StateChanged
        {
            add => Handlers += value;
            remove { Handlers -= value; Interlocked.Increment(ref Unsubscribed); }
        }
        public void BindAi(SdkMcpServer server) { }
        public IDisposable AttachOperator() => throw new NotSupportedException();
        public void Dispose() { }
    }
}
