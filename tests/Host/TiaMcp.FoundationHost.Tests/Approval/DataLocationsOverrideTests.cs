using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using Xunit;

// Logic, FoundationHost and ToolPipeline share the protocol library's single DataLocations, so one test override redirects them all.
public sealed class DataLocationsOverrideTests
{
    [Fact]
    public void LogicApprovalSettingsFollowTheProtocolOverride()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "tia-locations-override-" + Guid.NewGuid().ToString("N"));
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(scratch, scratch, scratch, scratch);
            Assert.Equal("TiaMcp.Core.Protocol", typeof(DataLocations).Assembly.GetName().Name);
            Assert.Equal(Path.Combine(scratch, "config", "approval.settings"), ApprovalSettings.SettingsPath);
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }
}
