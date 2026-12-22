using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core.Protocol;
using TiaMcp.FoundationHost;
using TiaMcp.Tests.Shared;

// A Workbench attached to the stdio session inside the wire golden host process (GitHub issue 51). The operator pipe accepts only the
// bundle's Workbench image, so this participant speaks the same protocol to the product's OperatorConnection over in-memory streams.
// The test starts it by writing Request, whose text is one of the modes below, into the host's data directory.
internal sealed class WireWorkbench : IDisposable
{
    internal const string Request = "wire-workbench";
    // Attached, no call.
    internal const string Idle = "idle";
    // A read that runs until the test writes WireFaultTools.HoldRelease / the session signals its end / the host has released its transport.
    internal const string UntilReleased = "until-released", UntilClosing = "until-closing", UntilTransportReleased = "until-transport-released";
    // Written once the participant is attached and its read, if any, is running; and once that read has ended.
    internal const string Ready = "wire-workbench-ready", Done = "wire-workbench-done";
    // Written when the participant ends: the session states it received, one JSON object per line.
    internal const string States = "wire-workbench-states";
    private const string HeldMode = "workbench-held";
    private readonly HostOptions options;
    private readonly string directory = Environment.GetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY")!;
    private readonly CancellationTokenSource hostEnded = new();
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task attending;
    private WorkerClient? worker;

    internal WireWorkbench(HostOptions options) { this.options = options; attending = Task.Run(Attend); }

    internal IReadOnlyList<McpServerTool> Install(IFoundationSessionWorker worker, IReadOnlyList<McpServerTool> tools)
    {
        this.worker = (WorkerClient)worker;
        return WireFaultTools.Install(worker, tools)
            .Select(tool => tool.ProtocolTool.Name == WireFaultTools.WorkerSubclass ? new HeldTool(tool, this) : tool).ToArray();
    }

    // Called after the host has returned, so its stdio transport is released. The product's operator endpoint waits for its connections too.
    internal void Finish()
    {
        hostEnded.Cancel();
        attending.WaitAsync(TestDeadlines.Hang).GetAwaiter().GetResult();
    }

    private async Task Attend()
    {
        string path = Path.Combine(directory, Request);
        while (!File.Exists(path))
        {
            if (hostEnded.IsCancellationRequested) return;
            await Task.Delay(20);
        }
        string mode = File.ReadAllText(path);
        var session = worker!.OwnerSession!;
        var states = new ConcurrentQueue<JsonNode>();
        using var registration = new HostRegistration(options, "S-1-5-21-1-2-3-1001", Path.Combine(directory, "workbench"), error => throw error);
        using var membership = registration.Register(session);
        await using (var panel = await OperatorSessionTestsPlc.Peer.Operator(registration, session.SessionKey))
        {
            await using var subscription = panel.Client.RegisterNotificationHandler(OperatorProtocol.SessionStateNotification, (notification, _) =>
            { states.Enqueue(notification.Params!.DeepClone()); return ValueTask.CompletedTask; });
            if (mode != Idle)
            {
                // The session's end can close the connection before the read ends, so only the session tells when it has.
                _ = panel.Client.CallToolAsync(WireFaultTools.WorkerSubclass, new Dictionary<string, object?> { ["mode"] = HeldMode }).AsTask()
                    .ContinueWith(call => { _ = call.Exception; }, TaskScheduler.Default);
                await entered.Task.WaitAsync(TestDeadlines.Hang);
            }
            File.WriteAllText(Path.Combine(directory, Ready), "");
            using var closing = mode == UntilClosing ? session.Closed.Register(() => release.TrySetResult()) : default;
            using var ended = mode == UntilTransportReleased ? hostEnded.Token.Register(() => release.TrySetResult()) : default;
            if (mode == UntilReleased) _ = ReleaseOnRequest();
            if (mode != Idle)
            {
                while ((bool?)session.Snapshot()["callInProgress"] == true) await Task.Delay(5);
                File.WriteAllText(Path.Combine(directory, Done), "");
            }
            await Task.Delay(Timeout.Infinite, hostEnded.Token).ContinueWith(_ => { }, TaskScheduler.Default);
            // The connection waits for its running read, so the state after the session's end and the read's end always arrives.
            using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
            while (!states.Any(state => (string?)state["endReason"] == "session-ended" && (bool?)state["callInProgress"] == false))
                await Task.Delay(5, deadline.Token);
        }
        File.WriteAllLines(Path.Combine(directory, States), states.Select(state => state.ToJsonString()));
    }

    private async Task ReleaseOnRequest()
    {
        while (!File.Exists(Path.Combine(directory, WireFaultTools.HoldRelease)) && !hostEnded.IsCancellationRequested) await Task.Delay(20);
        release.TrySetResult();
    }

    public void Dispose() => hostEnded.Dispose();

    // The Workbench's read does not observe its caller's cancellation, as a worker read that TIA is already executing.
    private sealed class HeldTool(McpServerTool inner, WireWorkbench owner) : McpServerTool
    {
        public override Tool ProtocolTool => inner.ProtocolTool;
        public override IReadOnlyList<object> Metadata => inner.Metadata;
        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken =
                default)
        {
            if (request.Params?.Arguments?.TryGetValue("mode", out var mode) == true && mode.ValueEquals(HeldMode))
            {
                owner.entered.TrySetResult();
                await owner.release.Task;
                return await inner.InvokeAsync(request, CancellationToken.None);
            }
            return await inner.InvokeAsync(request, cancellationToken);
        }
    }
}
