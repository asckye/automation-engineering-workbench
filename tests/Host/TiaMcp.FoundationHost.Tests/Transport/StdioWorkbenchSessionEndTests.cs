using System.Diagnostics;
using System.Text.Json.Nodes;
using TiaMcp.Tests.Shared;
using Xunit;
using Xunit.Abstractions;

// GitHub issue 51: a stdio client closes stdin while a Workbench is attached to its session, with or without a running read.
// Every test drives the real host process; WireWorkbench is the attached Workbench.
public sealed class StdioWorkbenchSessionEndTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(WireWorkbench.Idle)] [InlineData(WireWorkbench.UntilReleased)]
    [InlineData(WireWorkbench.UntilClosing)] [InlineData(WireWorkbench.UntilTransportReleased)]
    public async Task The_host_ends_quietly_wherever_the_workbench_read_ends(string mode)
    {
        using var host = await Attached(mode);
        if (mode == WireWorkbench.UntilReleased)
        {
            File.WriteAllText(Path.Combine(host.Directory, WireFaultTools.HoldRelease), "");
            await Written(host, WireWorkbench.Done);
        }
        host.CloseInput();
        var rest = await host.ReadToEnd();
        Assert.True(await host.WaitForExit(TestDeadlines.Hang), host.Diagnostics());
        output.WriteLine($"{string.Join("\n", rest)}\n{host.ErrorOutput()}");

        Assert.Equal("", host.ErrorOutput());
        Assert.Equal(0, host.ExitCode);
        Assert.All(rest, line => Assert.Equal(WireHost.SessionStateMethod, WireHost.MethodOf(line)));
        var last = JsonNode.Parse(rest[^1])!["params"]!;
        Assert.Equal("session-ended", (string?)last["endReason"]);
        if (mode is WireWorkbench.Idle or WireWorkbench.UntilReleased) Assert.False((bool?)last["callInProgress"]);
        if (mode == WireWorkbench.UntilTransportReleased) Assert.True((bool?)last["callInProgress"]);
        AssertWorkbenchSawTheEnd(host);
    }

    // As StdioSessionEndTests.A_client_that_no_longer_reads_does_not_hold_the_exit, while a Workbench read outlives the transport.
    [Fact]
    public async Task A_client_that_no_longer_reads_does_not_hold_the_exit_while_a_workbench_read_runs()
    {
        // The state with the attached Workbench and the reply arrive in either order; nothing is pending once both were read.
        bool attached = false, replied = false;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = await Attached(WireWorkbench.UntilTransportReleased, line =>
        {
            if (WireHost.ReplyId(line) == "17") replied = true;
            else if (WireHost.MethodOf(line) == WireHost.SessionStateMethod
                && (int?)JsonNode.Parse(line)!["params"]!["participants"]!["workbench"] == 1) attached = true;
            if (!attached || !replied) return false;
            stopped.TrySetResult();
            return true;
        });
        await host.Request(WireRequests.Method(17, "ping"), 17);
        await stopped.Task.WaitAsync(TestDeadlines.Hang);
        // Enough replies to nearly fill the pipe that nobody reads: the final state no longer fits.
        for (int id = 100; id < 200; id++) await host.Send(WireRequests.Method(id, "ping"));
        host.CloseInput();
        var watch = Stopwatch.StartNew();
        // Two seconds for the notifier and one for the transport drain; the rest is process teardown on a loaded machine.
        bool exited = await host.WaitForExit(TimeSpan.FromSeconds(15));
        output.WriteLine($"exited={exited} after {watch.ElapsedMilliseconds} ms\n{host.ErrorOutput()}");
        Assert.True(exited, host.Diagnostics());
        Assert.Equal(0, host.ExitCode);
        Assert.Equal("STDIO frame cut at shutdown after the one-second drain timeout.", host.ErrorOutput().Trim());
        AssertWorkbenchSawTheEnd(host);
    }

    private static async Task<WireHost> Attached(string mode, Func<string, bool>? stopReadingAfter = null)
    {
        var host = await WireHost.Start("21", "stdio", inject: true, stopReadingAfter);
        try
        {
            await host.Request(WireRequests.Initialize(1, "2025-06-18"), 1);
            await host.Send(WireRequests.Initialized);
            // The first call subscribes this client to the session's states.
            await host.Request(WireRequests.Call(2, "GetApprovalStatus", "{}"), 2);
            string request = Path.Combine(host.Directory, WireWorkbench.Request);
            File.WriteAllText(request + ".tmp", mode);
            File.Move(request + ".tmp", request);
            await Written(host, WireWorkbench.Ready);
            return host;
        }
        catch { host.Dispose(); throw; }
    }

    private static async Task Written(WireHost host, string name)
    {
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (!File.Exists(Path.Combine(host.Directory, name))) await Task.Delay(20, deadline.Token);
    }

    // The newest state the Workbench received: the session has ended and so has its read.
    private static void AssertWorkbenchSawTheEnd(WireHost host)
    {
        var last = File.ReadAllLines(Path.Combine(host.Directory, WireWorkbench.States)).Select(line => JsonNode.Parse(line)!)
            .MaxBy(state => (long)state["revision"]!)!;
        Assert.Equal("session-ended", (string?)last["endReason"]);
        Assert.False((bool?)last["callInProgress"]);
    }
}
