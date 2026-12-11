using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6E (ADR 0056): the first-level folders of src/ are exactly the six architecture folders (Core, Openness, Channels, Host,
// Workbench, Tooling). 6E-1 moved Logic and Shared under Core, the channels under Channels and the tools and Updater under Tooling;
// 6E-2 moved the adapters and the worker under Openness and the host projects under Host.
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
}
