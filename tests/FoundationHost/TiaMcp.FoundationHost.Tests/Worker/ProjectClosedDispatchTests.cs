using System.Text.Json.Nodes;
using Xunit;

// ISSUE-29: the product dispatcher's failure boundary (net48 fault fixture) when the bound project was closed in the TIA UI.
public sealed class ProjectClosedDispatchTests
{
    private const string Disposed = "The object has either been disposed or stopped running.";

    private static JsonObject Run(string scenario) => SafetyLoginFrameworkTests.RunFixture("project-closed", scenario);

    [Fact]
    public void A_read_on_a_closed_project_is_refused_before_operation_with_project_closed()
    {
        var row = Run("read-closed");
        Assert.Equal("RejectedBeforeNative", (string?)row["outcome"]);
        Assert.Equal("project-closed", (string?)row["evidence"]?["condition"]);
        Assert.False((bool?)row["evidence"]?["mayHaveChanged"]);
        Assert.StartsWith("The bound project was closed in TIA Portal.", (string?)row["message"]);
        Assert.True((bool?)row["projectClosed"]);
        Assert.Equal(1, (int?)row["probes"]);
    }

    [Fact]
    public void A_confirmed_write_is_refused_at_the_identity_gate_without_an_extra_project_read()
    {
        var row = Run("identity-closed");
        Assert.Equal("RejectedBeforeNative", (string?)row["outcome"]);
        Assert.Equal("project-closed", (string?)row["evidence"]?["condition"]);
        Assert.Equal(0, (int?)row["operationCalls"]);
        Assert.Equal(1, (int?)row["probes"]);
        Assert.True((bool?)row["projectClosed"]);
    }

    [Fact]
    public void A_write_running_when_the_project_closes_stays_unknown_and_says_so()
    {
        var row = Run("write-closed");
        Assert.Equal("Unknown", (string?)row["outcome"]);
        Assert.True((bool?)row["evidence"]?["projectClosed"]);
        Assert.StartsWith("The bound project was closed in TIA Portal during this write; whether TIA kept any part of it is unknown.",
            (string?)row["message"]);
        Assert.EndsWith(Disposed, (string?)row["message"]);
        Assert.Equal(1, (int?)row["operationCalls"]);
    }

    [Fact]
    public void A_disposed_sub_object_keeps_the_existing_read_failure()
    {
        var row = Run("read-sub-object");
        Assert.Equal("ReadFailed", (string?)row["outcome"]);
        Assert.Equal(Disposed, (string?)row["message"]);
        Assert.Null(row["evidence"]?["condition"]);
        Assert.False((bool?)row["projectClosed"]);
        Assert.Equal(1, (int?)row["probes"]);
    }

    [Fact]
    public void Another_identity_gate_failure_keeps_the_native_admission_refusal()
    {
        var row = Run("identity-other");
        Assert.Equal("RejectedBeforeNative", (string?)row["outcome"]);
        Assert.Null(row["evidence"]?["condition"]);
        Assert.Equal("IOException", (string?)row["evidence"]?["exceptionType"]);
        Assert.False((bool?)row["projectClosed"]);
    }
}
