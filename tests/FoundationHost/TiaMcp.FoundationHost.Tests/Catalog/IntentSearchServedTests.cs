using System.Text.Json.Nodes;
using Xunit;

// FindTools through the served FoundationHost path with each release's own roster and descriptions (AI-DX-1).
[Collection(BundleSelectionCollection.Name)]
public sealed class IntentSearchServedTests
{
    public static IEnumerable<object[]> Cases => new[] { "14sp1", "17", "21" }.SelectMany(release => new[]
    {
        new object[] { release, "组件库 检索", "ListStandardPackages" },
        new object[] { release, "对标 库块", "ComparePlcBlockWithLibrary" },
        new object[] { release, "状态机 图", "AnalyzePlcReferences" },
        new object[] { release, "梯形图 双线圈", "AuditEngineeringExports" },
        new object[] { release, "compare library block nonexistent-capability", "ComparePlcBlockWithLibrary" },
    }).Concat(new[] { "17", "21" }.Select(release => new object[] { release, "软件单元 列出", "ListPlcSoftwareUnits" }));

    [Theory, MemberData(nameof(Cases))]
    public async Task Intent_queries_find_the_expected_tool_in_the_first_five_of_the_served_roster(string release, string query, string expected)
    {
        using var fixture = new DiscoveryFixture(release);
        Assert.Contains(fixture.Tools, tool => tool.ProtocolTool.Name == expected);
        var found = await fixture.Call("FindTools", new { query, limit = 5 });
        var names = found["data"]!["items"]!.AsArray().Chunk(3).Select(row => ((string)row[0]!).Split('(')[0]).ToArray();
        Assert.Contains(expected, names);
    }
}
