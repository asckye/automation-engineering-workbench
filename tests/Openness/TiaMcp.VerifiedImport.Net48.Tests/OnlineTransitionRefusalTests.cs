using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Online;
using Xunit;

namespace TiaMcp.VerifiedImport.Net48.Tests;

public sealed class OnlineTransitionRefusalTests
{
    [Fact]
    public void Route_refused_before_download_is_a_definite_refusal()
    {
        var adapter = new OnlineDownloadAdapter();
        adapter.FixtureSession.Download.Configuration.Apply = () => false;
        var request = new OnlineRequest { Operation = "DownloadPlc", DryRun = false, SoftwarePath = "PLC",
            TargetIpAddress = "192.0.2.1", DownloadScope = "software" };
        var result = adapter.DownloadToPlc(request);
        Assert.Equal(0, adapter.FixtureSession.Download.Calls);
        Assert.False(result.Ok);
        Assert.Equal(false, result.Meta!["mayHaveChanged"]);
        Assert.Equal(false, result.Meta["writeAttempted"]);
        Assert.Equal(true, result.Meta["routeConfigurationAttempted"]);
        Assert.Equal(true, result.Meta["routeConfigurationChanged"]);
        var completion = OnlineCompletionPolicy.Complete(request, result, true);
        Assert.False(completion.MayHaveChanged);
        Assert.False(completion.OutcomeUnknown);
    }

    [Fact]
    public void Unreadable_route_before_download_keeps_the_outcome_unknown()
    {
        var adapter = new OnlineDownloadAdapter();
        var download = adapter.FixtureSession.Download;
        download.Configuration.Modes[0].PcInterfaces[0].TargetInterfaces[0].Addresses.FindUnavailable = true;
        var request = new OnlineRequest { Operation = "DownloadPlc", DryRun = false, SoftwarePath = "PLC",
            TargetIpAddress = "192.0.2.1", DownloadScope = "software" };
        var result = adapter.DownloadToPlc(request);
        Assert.Equal(0, download.Calls);
        Assert.False(result.Ok);
        Assert.Equal(false, result.Meta!["writeAttempted"]);
        Assert.Equal(true, result.Meta["mayHaveChanged"]);
        var completion = OnlineCompletionPolicy.Complete(request, result, true);
        Assert.True(completion.MayHaveChanged);
        Assert.True(completion.OutcomeUnknown);
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("provider", false)]
    [InlineData("route", false)]
    [InlineData("download", true)]
    public void Download_reply_records_dispatch(string failure, bool issued)
    {
        var adapter = new OnlineDownloadAdapter();
        adapter.FixtureSession.Failure = failure;
        if (failure == "route") adapter.FixtureSession.Download.Configuration.Modes.Clear();
        var reply = adapter.DownloadToPlc(new OnlineRequest { Operation = "DownloadPlc", SoftwarePath = "PLC",
            TargetIpAddress = "192.0.2.1", DryRun = false, DownloadScope = "software" });
        Assert.Equal(issued ? 1 : 0, adapter.FixtureSession.Download.Calls);
        Assert.False(reply.Ok);
        Assert.NotNull(reply.Meta);
        Assert.Equal(issued, reply.Meta["writeAttempted"]);
        var completion = OnlineCompletionPolicy.Complete(new OnlineRequest { Operation = "DownloadPlc", DryRun = false }, reply, true);
        Assert.Equal(issued, completion.OutcomeUnknown);
    }

}
