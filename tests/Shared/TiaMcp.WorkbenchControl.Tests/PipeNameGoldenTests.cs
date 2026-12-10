using TiaMcp.Core.Security;
using TiaOpenness.Shared;
using TiaMcp.Core.Protocol;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using Xunit;

namespace TiaMcp.WorkbenchControl.Tests;

// Pipe names are a wire contract between the host, the Workbench and the approval client of the same user and data root.
public sealed class PipeNameGoldenTests
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Scope = @"C:\golden\data\config\approval.settings";
    private const string UnixScope = "/golden/data/config/approval.settings";

    [WindowsPipeFact]
    public void WorkbenchControlPipeNameIsPinned()
        => Assert.Equal("TiaMcp.Workbench.v1.2decb99e8ced20a5d4666f36e0681259f9245082d0c4c6473da74bdd8e2cb5e9",
            WorkbenchControlPipe.Name(Scope, Sid));

    [WindowsPipeFact]
    public void ApprovalPipeNameIsPinned()
        => Assert.Equal("TiaMcp.Approval.v1.bb13d2250b4de2e83aadae8de8631185f328247e8a2c2514188f2f12cdd5002b",
            ApprovalPipe.Name(Scope, Sid));

    [WindowsPipeFact]
    public void OperatorPipeNameIsPinned()
        => Assert.Equal("TiaMcp.Operator.v1.6e6cf5467c5c3f209a5a9ee1540bc2c30ee022e87f6460d4549ad68cbbed7ce5",
            OperatorPipe.Name(Sid, @"C:\golden\data", 1, 1));

    // Off Windows the same contract hashes the POSIX full path; on Windows these run the pinned Windows vectors above as well.
    [Fact]
    public void WorkbenchControlPipeNameIsPinnedForTheNativePath()
    {
        if (OperatingSystem.IsWindows()) WorkbenchControlPipeNameIsPinned();
        else Assert.Equal("TiaMcp.Workbench.v1.56f43c060a15f9d8b6552835e35b6ede956cedf1d308cd685502455bc41470bf",
            WorkbenchControlPipe.Name(UnixScope, Sid));
    }

    [Fact]
    public void ApprovalPipeNameIsPinnedForTheNativePath()
    {
        if (OperatingSystem.IsWindows()) ApprovalPipeNameIsPinned();
        else Assert.Equal("TiaMcp.Approval.v1.c48cf93fb1b82eb11be1f39385a89693f8caf9dbf3d30fbde492d65afb263ad3",
            ApprovalPipe.Name(UnixScope, Sid));
    }

    [Fact]
    public void OperatorPipeNameIsPinnedForTheNativePath()
    {
        if (OperatingSystem.IsWindows()) OperatorPipeNameIsPinned();
        else Assert.Equal("TiaMcp.Operator.v1.a40b554b231e50e1e73e13d36ed5bcaadd5792d2ba26842d56084977836bdf68",
            OperatorPipe.Name(Sid, "/golden/data", 1, 1));
    }

    [Fact]
    public void CurrentApprovalPipeNameFollowsTheDataLocationsOverride()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "tia-pipe-golden-" + Guid.NewGuid().ToString("N"));
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(scratch, scratch, scratch, scratch);
            if (!OperatingSystem.IsWindows())
            {
                // The current user SID comes from WindowsIdentity, so off Windows only the settings path is observable.
                Assert.Equal(Path.Combine(scratch, "config", "approval.settings"), ApprovalSettings.SettingsPath);
                Assert.Throws<PlatformNotSupportedException>(() => ApprovalPipe.CurrentName);
                Assert.Throws<PlatformNotSupportedException>(() => WorkbenchControlPipe.CurrentName);
                return;
            }
            Assert.Equal(ApprovalPipe.Name(Path.Combine(scratch, "config", "approval.settings"), ApprovalPipe.CurrentSid), ApprovalPipe.CurrentName);
            Assert.Equal(WorkbenchControlPipe.Name(Path.Combine(scratch, "config", "approval.settings"), LocalPipeSecurity.CurrentSid),
                WorkbenchControlPipe.CurrentName);
        }
        finally
        {
            DataLocations.OverrideForTests.Value = previous;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
        }
    }
}
