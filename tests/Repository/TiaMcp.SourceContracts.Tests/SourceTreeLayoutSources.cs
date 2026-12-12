using System.Text.Json;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6E (ADR 0056): the first-level folders of src/ are exactly the six architecture folders (Core, Openness, Channels, Host,
// Workbench, Tooling). 6E-1 moved Logic and Shared under Core, the channels under Channels and the tools and Updater under Tooling;
// 6E-2 moved the adapters and the worker under Openness and the host projects under Host. 6E-3a mirrored the folders in tests/ (the
// ten first-level folders below) and dropped the historical Engine, KeptCode and Studio names from test projects and suite keys.
public sealed class SourceTreeLayoutSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    private static readonly string[] Allowed =
        ["Channels", "Core", "Host", "Openness", "Tooling", "Workbench"];

    // Tracked files only: ignored leftovers (publish output, .user files, emptied folders) of a developer checkout do not count.
    private static string[] Sources() => Repository.GitFiles(Root, "src").ToArray();

    private static string[] Folders() =>
        Sources().Select(path => path.Split('/')).Where(parts => parts.Length > 2).Select(parts => parts[1]).Distinct().Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void First_level_source_folders_are_the_architecture_folders()
    {
        Assert.Equal(Allowed.Order(StringComparer.Ordinal), Folders());
    }

    [Fact]
    public void Every_source_project_lives_under_an_architecture_folder()
    {
        var projects = Sources().Where(path => path.EndsWith(".csproj", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(projects);
        foreach (var project in projects)
        {
            var parts = project.Split('/');
            Assert.True(parts.Length > 2 && Allowed.Contains(parts[1]), project);
        }
    }

    [Theory]
    [InlineData("Logic")]
    [InlineData("Shared")]
    [InlineData("WorkerChannel")]
    [InlineData("OnlineChannels")]
    [InlineData("Tools")]
    [InlineData("Updater")]
    [InlineData("Adapters")]
    [InlineData("Adapters.Contracts")]
    [InlineData("PlcWorker")]
    [InlineData("FoundationHost")]
    [InlineData("ToolPipeline")]
    public void Retired_first_level_folder_is_gone(string name)
    {
        Assert.DoesNotContain(name, Folders());
        Assert.False(Sources().Any(path => path.StartsWith("src/" + name + "/", StringComparison.Ordinal)), name);
    }

    // tests/ mirrors the six source folders and keeps the four non-mirrored roots: eng/release tests, repository contracts, linked
    // helpers and fixture projects. tests/test-suites.json is the only file at that level.
    private static readonly string[] AllowedTestFolders =
        ["Channels", "Core", "Host", "Openness", "Release", "Repository", "Shared", "TestFixtures", "Tooling", "Workbench"];

    private static string[] TestFiles() => Repository.GitFiles(Root, "tests").ToArray();

    [Fact]
    public void First_level_test_folders_mirror_the_source_folders()
    {
        var folders = TestFiles().Select(path => path.Split('/')).Where(parts => parts.Length > 2).Select(parts => parts[1])
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(AllowedTestFolders.Order(StringComparer.Ordinal), folders);
        Assert.Equal(new[] { "tests/test-suites.json" }, TestFiles().Where(path => path.Split('/').Length == 2).ToArray());
    }

    [Fact]
    public void No_test_project_lives_in_the_helper_root()
    {
        Assert.Empty(TestFiles().Where(path => path.StartsWith("tests/Shared/", StringComparison.Ordinal)
            && path.EndsWith(".csproj", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Adapters")]
    [InlineData("FoundationHost")]
    [InlineData("Generation")]
    [InlineData("KeptCode")]
    [InlineData("Studio")]
    [InlineData("Tools")]
    [InlineData("Updater")]
    [InlineData("WorkerChannel")]
    public void Retired_first_level_test_folder_is_gone(string name)
    {
        Assert.False(TestFiles().Any(path => path.StartsWith("tests/" + name + "/", StringComparison.Ordinal)), name);
    }

    [Theory]
    [InlineData("Engine")]
    [InlineData("KeptCode")]
    [InlineData("Studio")]
    public void No_test_project_carries_a_historical_name(string word)
    {
        var projects = TestFiles().Where(path => path.EndsWith(".csproj", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(projects);
        Assert.Empty(projects.Where(path => Path.GetFileNameWithoutExtension(path).Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("Engine")]
    [InlineData("KeptCode")]
    [InlineData("Studio")]
    public void No_suite_key_carries_a_historical_name(string word)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "tests/test-suites.json")));
        var keys = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.NotEmpty(keys);
        var spaced = word == "KeptCode" ? "kept-code" : word.ToLowerInvariant();
        Assert.Empty(keys.Where(key => key.Contains(spaced, StringComparison.OrdinalIgnoreCase)));
    }
}
