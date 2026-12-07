using TiaMcp.Core.Security;
using TiaOpenness.Shared;
using Xunit;

namespace TiaMcp.WorkbenchControl.Tests;

// Pipe names are a wire contract between the host, the Workbench and the approval client of the same user and data root.
public sealed class PipeNameGoldenTests
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Scope = @"C:\golden\data\config\approval.settings";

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

    [Fact]
    public void CurrentApprovalPipeNameFollowsTheDataLocationsOverride()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "tia-pipe-golden-" + Guid.NewGuid().ToString("N"));
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(scratch, scratch, scratch, scratch);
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
