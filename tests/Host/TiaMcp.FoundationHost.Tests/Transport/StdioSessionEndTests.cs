using System.Diagnostics;
using System.Text.Json.Nodes;
using TiaMcp.Tests.Shared;
using Xunit;
using Xunit.Abstractions;

// GitHub issue 50: a stdio client that closes stdin and reads stdout to its end gets the final session state.
// Every test drives the real host process.
public sealed class StdioSessionEndTests(ITestOutputHelper output)
{
    [Theory, InlineData(0), InlineData(500)]
    public async Task The_last_notification_reports_the_ended_session_and_its_calls(int idleMilliseconds)
    {
        using var host = await Connect();
        await host.Request(WireRequests.Method(2, "tools/list", "{}"), 2);
        await host.Request(WireRequests.Call(3, "GetApprovalStatus", "{}"), 3);
        await host.Request(WireRequests.Call(4, "GetApprovalStatus", "{}"), 4);
        await Task.Delay(idleMilliseconds);
        host.CloseInput();
        var rest = await Finish(host);

        Assert.All(rest, line => Assert.Equal(WireHost.SessionStateMethod, WireHost.MethodOf(line)));
        AssertEnded(rest, "GetApprovalStatus", "GetApprovalStatus");
    }

    [Fact]
    public async Task A_session_without_calls_ends_without_output()
    {
        using var host = await Connect();
        await host.Request(WireRequests.Method(2, "tools/list", "{}"), 2);
        host.CloseInput();
        Assert.Empty(await Finish(host));
    }

    // At EOF the SDK waits for the calls it has started; the host must not end the session under them.
    [Fact]
    public async Task A_call_in_flight_at_the_end_of_input_still_answers_before_the_final_state()
    {
        using var host = await Connect(inject: true);
        await host.Send(WireRequests.Call(3, WireFaultTools.WorkerSubclass, "{\"mode\":\"hold\"}"));
        await Entered(host);
        host.CloseInput();
        Assert.False(await host.WaitForExit(TimeSpan.FromMilliseconds(500)), "The host left a running call.");
        File.WriteAllText(Path.Combine(host.Directory, WireFaultTools.HoldRelease), "");
        var rest = await Finish(host);

        var reply = JsonNode.Parse(Assert.Single(rest, line => WireHost.ReplyId(line) == "3"))!;
        Assert.Equal("hold", (string?)reply["result"]!["structuredContent"]!["data"]!["mode"]);
        AssertEnded(rest, WireFaultTools.WorkerSubclass);
    }

    // A stop request while stdin is open, with a call that ends only through its cancellation token.
    [Fact]
    public async Task A_stop_request_cancels_the_call_in_flight_and_sends_the_final_state()
    {
        using var host = await Connect(inject: true);
        await host.Send(WireRequests.Call(3, WireFaultTools.WorkerSubclass, "{\"mode\":\"hang\"}"));
        await Entered(host);
        File.WriteAllText(Path.Combine(host.Directory, WireGoldenHost.StopRequest), "");
        // The SDK logs its own warning for the cancelled request.
        var rest = await Finish(host, quiet: false);

        Assert.True(File.Exists(Path.Combine(host.Directory, WireFaultTools.HangCancelled)));
        AssertEnded(rest, WireFaultTools.WorkerSubclass);
    }

    // The client reads every reply, then stops reading while its end of the pipe stays open. Ping replies fill most of the pipe
    // so that the final state cannot fit and its write blocks; the transport's message about the cut frame proves that it did.
    [Fact]
    public async Task A_client_that_no_longer_reads_does_not_hold_the_exit()
    {
        // The state after the last call and that call's reply arrive in either order; nothing is pending once both were read.
        bool idle = false, replied = false;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = await Connect(stopReadingAfter: line =>
        {
            if (WireHost.ReplyId(line) == "17") replied = true;
            else if (WireHost.MethodOf(line) == WireHost.SessionStateMethod && JsonNode.Parse(line)!["params"] is { } state
                && (bool?)state["callInProgress"] == false && state["recentCalls"]!.AsArray().Count == 8) idle = true;
            if (!idle || !replied) return false;
            stopped.TrySetResult();
            return true;
        });
        for (int id = 10; id < 18; id++) await host.Request(WireRequests.Call(id, "GetApprovalStatus", "{}"), id);
        await stopped.Task.WaitAsync(TestDeadlines.Hang);
        for (int id = 100; id < 180; id++) await host.Send(WireRequests.Method(id, "ping"));
        host.CloseInput();
        var watch = Stopwatch.StartNew();
        // Two seconds for the notifier and one for the transport drain; the rest is process teardown on a loaded machine.
        bool exited = await host.WaitForExit(TimeSpan.FromSeconds(15));
        output.WriteLine($"exited={exited} after {watch.ElapsedMilliseconds} ms\n{host.ErrorOutput()}");
        Assert.True(exited, host.Diagnostics());
        Assert.Equal(0, host.ExitCode);
        Assert.Equal("STDIO frame cut at shutdown after the one-second drain timeout.", host.ErrorOutput().Trim());
        var rest = await host.ReadToEnd();
        Assert.Equal(80, rest.Count(line => line.StartsWith("{\"result\":{}", StringComparison.Ordinal)));
    }

    private static async Task<WireHost> Connect(bool inject = false, Func<string, bool>? stopReadingAfter = null)
    {
        var host = await WireHost.Start("21", "stdio", inject, stopReadingAfter);
        try
        {
            await host.Request(WireRequests.Initialize(1, "2025-06-18"), 1);
            await host.Send(WireRequests.Initialized);
            return host;
        }
        catch { host.Dispose(); throw; }
    }

    private static async Task Entered(WireHost host)
    {
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (!File.Exists(Path.Combine(host.Directory, WireFaultTools.HangEntered))) await Task.Delay(20, deadline.Token);
    }

    private async Task<List<string>> Finish(WireHost host, bool quiet = true)
    {
        var watch = Stopwatch.StartNew();
        var rest = await host.ReadToEnd();
        Assert.True(await host.WaitForExit(TestDeadlines.Hang), host.Diagnostics());
        output.WriteLine($"exit after {watch.ElapsedMilliseconds} ms\n{string.Join("\n", rest)}\n{host.ErrorOutput()}");
        if (quiet) Assert.Equal("", host.ErrorOutput());
        Assert.DoesNotContain("Operator endpoint", host.ErrorOutput(), StringComparison.Ordinal);
        Assert.Equal(0, host.ExitCode);
        return rest;
    }

    private static void AssertEnded(List<string> rest, params string[] calls)
    {
        Assert.NotEmpty(rest);
        Assert.Equal(WireHost.SessionStateMethod, WireHost.MethodOf(rest[^1]));
        var state = JsonNode.Parse(rest[^1])!["params"]!;
        Assert.Equal("session-ended", (string?)state["endReason"]);
        Assert.Equal("mcp", (string?)state["endedBy"]);
        Assert.Equal(calls, state["recentCalls"]!.AsArray().Select(call => (string)call!["tool"]!));
    }
}
