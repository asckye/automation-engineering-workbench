extern alias toolpipeline;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Generation.Tests;
using TiaOpenness.Shared;
using Xunit;
using Xunit.Abstractions;
using Server = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;

[Collection(BundleSelectionCollection.Name)]
public sealed class ComparePlcBlockWithLibraryToolTests(ITestOutputHelper output) : IDisposable
{
    private const string Name = "ComparePlcBlockWithLibrary";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-compare-tool", Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public void Schema_and_registration(string release)
    {
        using var host = new DiscoveryFixture(release);
        using var session = host.EnterSession();
        var tool = host.Tools.Single(t => t.ProtocolTool.Name == Name).ProtocolTool;
        var schema = tool.InputSchema;
        Assert.Equal(new[] { "libraryBlock" }, schema.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal(new[] { "libraryBlock", "filePath", "softwarePath", "blockPath", "guidelineProfile", "offset", "limit" },
            schema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Equal("plc-core", schema.GetProperty("properties").GetProperty("guidelineProfile").GetProperty("default").GetString());
        Assert.Equal(100, schema.GetProperty("properties").GetProperty("limit").GetProperty("default").GetInt32());
        Assert.True(tool.Annotations!.ReadOnlyHint);
        Assert.True(tool.Annotations.IdempotentHint);
        Assert.False(tool.Annotations.DestructiveHint);
        Assert.StartsWith("[L2][Validation][READ] ", tool.Description);
        Assert.DoesNotContain(Server.CatalogView.Lite, entry => entry.Name == Name);
    }

    [Fact]
    public async Task Refusal_envelope()
    {
        ComponentLibraryFixture.Install(Path.Combine(root, "standards"));
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(root, root, root, root);
            using var host = new DiscoveryFixture("21");
            var file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LibraryCompare", "FB_ValveCopy.scl");
            foreach (var (args, parameter) in new (object, string)[] {
                (new { libraryBlock = "lib:example.components/FB_Unknown", filePath = file }, "/libraryBlock"),
                (new { libraryBlock = "lib:example.components/FB_Valve2Pos", filePath = file, guidelineProfile = "wincc-unified" }, "/guidelineProfile")
            })
            {
                var reply = await host.Call(Name, args);
                Assert.Equal("INVALID_ARGUMENT", (string?)reply["error"]?["code"]);
                Assert.Equal(parameter, (string?)reply["error"]?["details"]?["parameter"]);
                Assert.Equal("not-started", (string?)reply["meta"]?["execution"]);
            }
            var ok = await host.Call(Name, new { libraryBlock = "lib:example.components/FB_Valve2Pos", filePath = file });
            Assert.True((bool?)ok["ok"], ok.ToJsonString());
            var data = ok["data"]!;
            Assert.Equal("file", (string?)data["documentSource"]!["mode"]);
            Assert.Equal(5, data["interfaceGaps"]!["gaps"]!.AsArray().Count);
            Assert.StartsWith("Compared FB_ValveCopy with lib:example.components/FB_Valve2Pos (1.0.0): 5 interface gap(s), ",
                (string?)data["summary"]);
            // The envelope pages the line hunks: meta.paging replaces the top-level offset and limit.
            string source = File.ReadAllText(Path.Combine(ComponentLibraryFixture.Basic, "sources", "plc", "FB_Valve2Pos.scl"))
                .Replace("#FaultLatch := FALSE;", "#FaultLatch := 0 <> 0;").Replace("#Hmi.Status.Basic.ErrorCode := 1;", "#Hmi.Status.Basic.ErrorCode := 2;");
            string twoHunks = Path.Combine(root, "FB_Valve2Pos.scl");
            File.WriteAllText(twoHunks, source);
            var page = await host.Call(Name, new { libraryBlock = "lib:example.components/FB_Valve2Pos", filePath = twoHunks, guidelineProfile = "",
                limit = 1 });
            Assert.True((bool?)page["ok"], page.ToJsonString());
            int hunks = (int)page["data"]!["diff"]!["hunkCount"]!;
            Assert.True(hunks > 1, page.ToJsonString());
            var paging = page["meta"]!["paging"]!;
            Assert.Equal(0, (int)paging["offset"]!);
            Assert.Equal(1, (int)paging["limit"]!);
            Assert.Equal(1, (int)paging["nextOffset"]!);
            Assert.False((bool)paging["complete"]!);
            Assert.False(page["data"]!.AsObject().ContainsKey("offset"));
            Assert.False(page["data"]!.AsObject().ContainsKey("limit"));
            var usage = await host.Call("GetToolUsage", new { toolName = Name });
            int usageLength = usage["data"]!.ToJsonString().Length;
            Assert.True(usageLength < ToolUsageCatalog.UsageCharacterLimit, "GetToolUsage: " + usageLength);
            output.WriteLine("structuredContent length: " + JsonSerializer.Serialize(ok).Length + "; GetToolUsage data length: " + usageLength);
        }
        finally { DataLocations.OverrideForTests.Value = previous; }
    }
}
