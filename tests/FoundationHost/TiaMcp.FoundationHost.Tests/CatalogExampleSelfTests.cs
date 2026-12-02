extern alias toolpipeline;
using System.Text.Json.Nodes;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;
using ModelContextProtocol.Server;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class CatalogExampleSelfTests
{
    [Fact]
    public async Task Missing_required_argument_fails_with_tool_name()
    {
        var tool = McpServerTool.Create((string required) => required, new() { Name = "RequiresArgument" });
        using var worker = new RecordingWorker("21", "Fixture.ap21");
        var finding = await CatalogCallHarness.Check(tool, new JsonObject(), worker);
        Assert.Contains("RequiresArgument", finding.Problem);
        Assert.Contains("required", finding.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Extra_wire_member_fails_with_tool_name_even_if_the_wrapper_handles_the_exception()
    {
        using var worker = new RecordingWorker("21", "Fixture.ap21", reply => reply!.AsObject().Add("Extra", null));
        var tool = McpServerTool.Create(async () =>
        {
            try { await worker.Call("hmi-unified.ExecuteUnifiedHmi", new JsonObject { ["dryRun"] = true }, default); }
            catch (IOException) { /* The wrapper translates the exception into a normal response. */ }
            return Host.V4Result("ExtraWireMember", new JsonObject(), completed: true);
        }, new() { Name = "ExtraWireMember" });
        var finding = await CatalogCallHarness.Check(tool, new JsonObject(), worker);
        Assert.Contains("ExtraWireMember", finding.Problem);
        Assert.Contains("Malformed hardware worker reply", finding.Problem);
    }

    [Fact]
    public async Task Preview_that_dispatches_a_native_write_fails_with_tool_name()
    {
        using var worker = new RecordingWorker("21", "Fixture.ap21");
        var tool = McpServerTool.Create(async (bool dryRun) =>
        {
            await worker.Call("hmi-unified.ExecuteUnifiedHmi", new JsonObject { ["dryRun"] = false }, default);
            return Host.V4Result("LeakingPreview", new JsonObject { ["dryRun"] = dryRun }, completed: true);
        }, new() { Name = "LeakingPreview" });
        var finding = await CatalogCallHarness.Check(tool, new JsonObject { ["dryRun"] = true }, worker);
        Assert.Contains("LeakingPreview", finding.Problem);
        Assert.Contains("NativeWrite", finding.Problem);
    }
}
