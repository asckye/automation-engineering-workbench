using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-5A: projects that tests only launch, load or copy live under tests/TestFixtures/.
public sealed class TestFixtureLayoutSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    private static string[] Files(string directory, string pattern) =>
        Directory.Exists(Path.Combine(Root, directory))
            ? Directory.EnumerateFiles(Path.Combine(Root, directory), pattern, SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
                .Where(path => !path.Split('/').Any(part => part is "bin" or "obj")).ToArray()
            : [];

    [Fact]
    public void No_fixture_project_remains_at_a_former_location()
    {
        Assert.Empty(Files("tests/Fixtures", "*.csproj"));
        Assert.Empty(Files("tests/Tools/PluginHostFixture", "*.csproj"));
        Assert.DoesNotContain(Files("tests/WorkerChannel", "*Fixture*.csproj"), path => path.Split('/').Length == 4);
        Assert.Empty(Files("tests/FoundationHost", "FakeApi.csproj"));
        foreach (var name in new[] { "Fixture", "OptionalDependency" })
            Assert.Empty(Files("tests/FoundationHost/TiaMcp.Engine.PromptRegistration.Tests", name + ".csproj"));
    }

    [Fact]
    public void Every_fixture_project_is_referenced_by_a_test_project_or_a_release_tool_path()
    {
        var fixtures = Files("tests/TestFixtures", "*.csproj");
        Assert.NotEmpty(fixtures);
        var referrers = new[] { "tests", "eng", "src" }
            .SelectMany(directory => Files(directory, "*.csproj").Concat(Files(directory, "*.props")).Concat(Files(directory, "*.targets")))
            .Concat(Files("eng/release", "*.cs"))
            .Concat(new[] { "TiaPortalOpenness.slnx", "eng/TiaPortalOpenness.Offline.slnf" })
            .Distinct().ToDictionary(path => path, path => File.ReadAllText(Path.Combine(Root, path)).Replace('\\', '/'));
        foreach (var fixture in fixtures)
        {
            var directory = fixture[..fixture.LastIndexOf('/')];
            var leaf = directory[(directory.LastIndexOf('/') + 1)..];
            string[] needles = [directory, leaf + "/" + fixture[(fixture.LastIndexOf('/') + 1)..]];
            Assert.True(referrers.Any(pair => pair.Key != fixture && !pair.Key.StartsWith(directory + "/", StringComparison.Ordinal)
                    && needles.Any(needle => pair.Value.Contains(needle, StringComparison.Ordinal))),
                "Fixture project is not referenced: " + fixture);
        }
    }
}
