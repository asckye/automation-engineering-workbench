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
                .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)).ToArray()
            : [];

    [Fact]
    public void No_fixture_project_remains_at_a_former_location()
    {
        Assert.Empty(Files("tests/Fixtures", "*.csproj"));
        Assert.Empty(Files("tests/Tools/PluginHostFixture", "*.csproj"));
        Assert.Empty(Files("tests/Tooling/PluginHostFixture", "*.csproj"));
        Assert.DoesNotContain(Files("tests/WorkerChannel", "*Fixture*.csproj"), path => path.Split('/').Length == 4);
        Assert.DoesNotContain(Files("tests/Channels", "*Fixture*.csproj"), path => path.Split('/').Length == 4);
        Assert.Empty(Files("tests/FoundationHost", "FakeApi.csproj"));
        Assert.Empty(Files("tests/Host", "FakeApi.csproj"));
        foreach (var name in new[] { "Fixture", "OptionalDependency" })
        {
            Assert.Empty(Files("tests/FoundationHost/TiaMcp.Engine.PromptRegistration.Tests", name + ".csproj"));
            Assert.Empty(Files("tests/Host/TiaMcp.PromptRegistration.Tests", name + ".csproj"));
        }
    }

    [Fact]
    public void Every_fixture_project_is_referenced_by_a_test_project_or_a_release_tool_path()
    {
        var fixtures = Files("tests/TestFixtures", "*.csproj");
        Assert.NotEmpty(fixtures);
        // A real consumer is a project, props or targets file outside tests/TestFixtures (a test project reference or copy step) or a
        // release-tool source. The solution files list every project, so they never count. A sibling fixture counts only while a chain of
        // sibling fixtures leads to a real consumer: a fixture that only another unconsumed fixture names is an orphan.
        var referrers = new[] { "tests", "eng", "src" }
            .SelectMany(directory => Files(directory, "*.csproj").Concat(Files(directory, "*.props")).Concat(Files(directory, "*.targets")))
            .Concat(Files("eng/release", "*.cs"))
            .Distinct().ToDictionary(path => path, path => File.ReadAllText(Path.Combine(Root, path)).Replace('\\', '/'));
        bool Names(string referrer, string fixture)
        {
            var directory = fixture[..fixture.LastIndexOf('/')];
            var leaf = directory[(directory.LastIndexOf('/') + 1)..];
            string[] needles = [directory, leaf + "/" + fixture[(fixture.LastIndexOf('/') + 1)..]];
            return referrer != fixture && !referrer.StartsWith(directory + "/", StringComparison.Ordinal)
                && needles.Any(needle => referrers[referrer].Contains(needle, StringComparison.Ordinal));
        }
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var fixture in fixtures.Where(fixture => !consumed.Contains(fixture)))
            {
                var consumers = referrers.Keys.Where(path => !path.StartsWith("tests/TestFixtures/", StringComparison.Ordinal)
                    || consumed.Any(other => path.StartsWith(other[..other.LastIndexOf('/')] + "/", StringComparison.Ordinal)));
                if (consumers.Any(path => Names(path, fixture))) changed |= consumed.Add(fixture);
            }
        }
        Assert.Empty(fixtures.Except(consumed).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_fixture_project_is_in_the_solution_and_the_offline_filter()
    {
        var fixtures = Files("tests/TestFixtures", "*.csproj");
        Assert.NotEmpty(fixtures);
        foreach (var solution in new[] { "TiaPortalOpenness.slnx", "eng/TiaPortalOpenness.Offline.slnf" })
        {
            var text = File.ReadAllText(Path.Combine(Root, solution));
            Assert.Empty(fixtures.Where(fixture => !text.Contains("\"" + fixture + "\"", StringComparison.Ordinal))
                .Select(fixture => solution + ": " + fixture));
        }
    }
}
