extern alias toolpipeline;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using TiaOpenness.Shared;
using Xunit;
using Data = toolpipeline::TiaMcp.FoundationHost.ReleaseCatalogData;

public sealed class LibrarySessionHintTests : IDisposable
{
    private const string Name = "ListStandardPackages";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-hint", Guid.NewGuid().ToString("N"));
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, Path.Combine(root, "standards"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static RequestContext<CallToolRequestParams> Request(string name, object args) => new(DispatchProxy.Create<IMcpServer, ServerProxy>()) {
        Params = new CallToolRequestParams { Name = name, Arguments = JsonSerializer.SerializeToElement(args).Deserialize<Dictionary<string, JsonElement>>() }
    };

    private JsonObject SessionData()
    {
        var previous = DataLocations.OverrideForTests.Value;
        try
        {
            DataLocations.OverrideForTests.Value = DataLocations.Resolve(AppContext.BaseDirectory, root, root, root);
            using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
            return SharedSessionState.For(worker).RuntimeData("21");
        }
        finally { DataLocations.OverrideForTests.Value = previous; }
    }

    [Fact]
    public void Session_data_has_no_libraries_field_for_an_empty_store()
    {
        Directory.CreateDirectory(Path.Combine(root, "standards"));
        Assert.False(SessionData().ContainsKey("libraries"));
    }

    [Fact]
    public void Session_data_lists_enabled_libraries_only()
    {
        ComponentLibraryFixture.Install(Store.UserRoot);
        ComponentLibraryFixture.Write(Path.Combine(Store.UserRoot, "example.other", "1.0.0"), (m, _) => m["id"] = "example.other");
        var preview = Store.Manage("disable", "example.other", "1.0.0", "", "", "", "", true, "");
        Store.Manage("disable", "example.other", "1.0.0", "", "", "", "", false, (string)preview["planHash"]!);
        var data = SessionData();
        Assert.Equal("libraries", data.Last().Key);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", data["libraries"]!.ToJsonString());
    }

    [Fact]
    public async Task ListStandardPackages_query_returns_cards_through_the_served_tool()
    {
        ComponentLibraryFixture.Install(Store.UserRoot);
        var tool = new FoundationV4Tool(new GenerationTool(Name, "21", () => Store), "21");
        var query = tool.ProtocolTool.InputSchema.GetProperty("properties").GetProperty("query");
        Assert.Equal("string", query.GetProperty("type").GetString());
        var result = (await tool.InvokeAsync(Request(Name, new { query = "valve" }))).StructuredContent!;
        Assert.True((bool?)result["ok"], result.ToJsonString());
        var first = result["data"]!["matches"]![0]!;
        Assert.Equal("FB_Valve2Pos", (string?)first["name"]);
        Assert.Equal("lib:example.components/FB_Valve2Pos", (string?)first["ref"]);
        var refused = (await tool.InvokeAsync(Request(Name, new { query = "   " }))).StructuredContent!;
        Assert.Equal("INVALID_ARGUMENT", (string?)refused["error"]?["code"]);
        Assert.Equal("not-started", (string?)refused["meta"]?["execution"]);
    }

    [Fact]
    public async Task ListStandardPackages_without_query_is_unchanged()
    {
        var tool = new GenerationTool(Name, "21", () => Store);
        foreach (var args in new object[] { new { }, new { query = "" } })
        {
            var result = (await tool.InvokeAsync(Request(Name, args))).StructuredContent!;
            Assert.Equal(ComponentLibraryFixture.RepositoryOnlyList(Store).ToJsonString(), result["data"]!.ToJsonString());
        }
        Assert.False(Directory.Exists(Store.UserRoot));
    }

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public void ListStandardPackages_is_lite_on_every_release(string release)
        => Assert.Contains(Name, Data.Rosters[release].LiteNames);

    [Theory, MemberData(nameof(GenerationToolTests.Releases), MemberType = typeof(GenerationToolTests))]
    public void Instructions_contain_the_library_hint(string release)
        => Assert.Contains("When GetSessionState data.libraries lists enabled component libraries, search them with ListStandardPackages(query) and "
            + "reuse a matching block's interface card before writing a new PLC block.", Data.Releases[release].Instructions);
}
