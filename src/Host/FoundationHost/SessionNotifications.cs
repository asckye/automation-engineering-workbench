using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModelContextProtocol.Server;
using ModelContextProtocol;
using TiaMcp.Core.Protocol;
using SdkMcpServer = global::ModelContextProtocol.Server.McpServer;

namespace TiaMcp.FoundationHost;

internal sealed class SessionNotifications : IAsyncDisposable
{
    private readonly IHostSession session;
    private readonly SdkMcpServer server;
    private readonly Action<Exception> report;
    private readonly Channel<JsonObject> pending = Channel.CreateBounded<JsonObject>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly CancellationTokenSource stopping = new();
    private readonly Task sending;
    private readonly Lazy<Task> stopped;
    internal SessionNotifications(IHostSession session, SdkMcpServer server, Action<Exception> report)
    {
        this.session = session; this.server = server; this.report = report;
        stopped = new(Stop);
        session.StateChanged += Publish;
        sending = Send();
    }
    private void Publish() => pending.Writer.TryWrite(session.Snapshot());
    private async Task Send()
    {
        try
        {
            await foreach (var state in pending.Reader.ReadAllAsync(stopping.Token).ConfigureAwait(false))
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                await server.SendNotificationAsync(OperatorProtocol.SessionStateNotification, state, cancellationToken: deadline.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or McpException)
        { if (!stopping.IsCancellationRequested) report(error); }
    }
    // Every caller waits for the one stop. A handler captured before it finds the channel complete and sends nothing.
    public ValueTask DisposeAsync() => new(stopped.Value);
    private async Task Stop()
    {
        session.StateChanged -= Publish;
        pending.Writer.TryComplete();
        var limit = TimeSpan.FromSeconds(2);
        stopping.CancelAfter(limit);
        // A stdio frame that has started ignores cancellation. When the client no longer reads, leave it to the transport's disposal to cut.
        if (await Task.WhenAny(sending, Task.Delay(limit)).ConfigureAwait(false) != sending) return;
        await sending.ConfigureAwait(false);
        stopping.Dispose();
    }
}
