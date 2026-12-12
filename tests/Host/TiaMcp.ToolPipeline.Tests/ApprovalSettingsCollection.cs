using Xunit;

// PipelineTests and SerializedCallGuardTests both rewrite approval.settings; one collection keeps them from ever overlapping, and its fixture
// points the process at the same private data folder (PipelineTests.Fixture's fixture-data) whichever class runs first.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApprovalSettingsCollection : ICollectionFixture<ApprovalDataDirectory>
{
    public const string Name = "approval-settings";
}

public sealed class ApprovalDataDirectory
{
    internal string Directory { get; } = Path.Combine(AppContext.BaseDirectory, "fixture-data");
    public ApprovalDataDirectory() => Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", Directory);
}