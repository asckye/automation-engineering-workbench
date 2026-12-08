using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

public sealed class WorkbenchLayoutTests
{
    private static string Root => Repository.FindRoot();

    private static HashSet<string> Tracked(string root)
    {
        var result = ProcessRunner.Run("git", ["ls-files", "-z"], root);
        ProcessRunner.RequireSuccess(result, "git ls-files");
        return result.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    // Repository-relative file paths that the release tool hard-codes under the given folders (the tool's own
    // source files). ARCH-3C reuses this with the eng/ folders.
    internal static IEnumerable<(string File, string Path)> HardCodedPaths(string root, string toolFolder, params string[] prefixes)
    {
        var literal = new Regex("\"((?:" + string.Join("|", prefixes.Select(Regex.Escape))
            + @")[^""\\{}*?<>$]*\.(?:cs|csproj|props|json|md|slnx|slnf|xaml|ico|txt))""");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, toolFolder), "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Split('/').Any(part => part is "bin" or "obj")) continue;
            foreach (Match match in literal.Matches(File.ReadAllText(file))) yield return (relative, match.Groups[1].Value);
        }
    }

    [Fact]
    public void Studio_folder_has_no_tracked_files_and_the_workbench_projects_exist()
    {
        var tracked = Tracked(Root);
        Assert.DoesNotContain(tracked, path => path.StartsWith("src/Studio/", StringComparison.Ordinal));
        foreach (var input in new[] { "src/Workbench/App/TiaOpenness.Gui.csproj", "src/Workbench/Core/TiaOpenness.Core.csproj",
            "src/Workbench/Contracts/TiaOpenness.Contracts.csproj", "src/Workbench/Launcher/Launcher.cs",
            "src/Workbench/Directory.Build.props", "src/Workbench/README.md" })
            Assert.Contains(input, tracked);
    }

    [Fact]
    public void Release_tool_path_constants_name_tracked_files_and_folders()
    {
        string root = Root;
        var tracked = Tracked(root);
        Assert.Contains(BundleLayoutChecks.Launcher, tracked);
        Assert.Contains(BundleLayoutChecks.GuiProject, tracked);
        Assert.Contains(BundleLayoutChecks.Source, tracked);
        Assert.Contains(BundleLayoutChecks.Validator, tracked);
        foreach (var folder in SourceCheck.Roots)
            Assert.Contains(tracked, path => path.StartsWith(folder + "/", StringComparison.Ordinal));
        Assert.Contains("src/Workbench", SourceCheck.Roots);
        Assert.DoesNotContain("src/Studio", SourceCheck.Roots);
    }

    [Fact]
    public void Release_tool_workbench_path_literals_name_tracked_files()
    {
        string root = Root;
        var tracked = Tracked(root);
        var literals = HardCodedPaths(root, "build-tools/release", "src/Workbench/").ToList();
        Assert.NotEmpty(literals);
        Assert.Empty(literals.Where(item => !tracked.Contains(item.Path)).Select(item => item.File + ": " + item.Path));
        Assert.Empty(HardCodedPaths(root, "build-tools/release", "src/Studio/").Select(item => item.File + ": " + item.Path));
    }

    [Fact]
    public void Source_check_sees_the_workbench_projects_under_their_folder_names()
    {
        var errors = new List<string>();
        var sources = SourceCheck.Sources(Root, errors).ToList();
        Assert.Empty(errors);
        foreach (var project in new[] { "App", "Core", "Contracts", "Launcher" })
            Assert.Contains(sources, source => source.Path.StartsWith("src/Workbench/" + project + "/", StringComparison.Ordinal) && source.Project == project);
        Assert.DoesNotContain(sources, source => source.Path.StartsWith("src/Studio/", StringComparison.Ordinal));
        Assert.DoesNotContain(SourceCheck.Sources(Root, [], ui: false), source => source.Project is "App" or "Launcher");
    }

    [Theory]
    [InlineData("src/Core/Protocol/Locations/BundleLayout.cs")]
    [InlineData("src/Updater/Updater.cs")]
    public void Runtime_anchors_into_the_workbench_name_tracked_files_or_folders(string file)
    {
        string root = Root;
        var tracked = Tracked(root);
        string source = File.ReadAllText(Path.Combine(root, file));
        var anchors = new List<string>();
        foreach (Match match in Regex.Matches(source, "\"(src/Workbench/[^\"]*)\""))
            anchors.Add(match.Groups[1].Value.Split("/bin")[0].TrimEnd('/'));
        foreach (Match match in Regex.Matches(source, @"""src""\s*,\s*""Workbench""(?:\s*,\s*""[^""]+"")*"))
            anchors.Add(string.Join("/", Regex.Matches(match.Value, @"""([^""]+)""").Select(part => part.Groups[1].Value)));
        Assert.NotEmpty(anchors);
        Assert.All(anchors, anchor => Assert.True(tracked.Contains(anchor)
            || tracked.Any(path => path.StartsWith(anchor + "/", StringComparison.Ordinal)), file + ": " + anchor));
        Assert.DoesNotContain("src/Studio", source);
        Assert.DoesNotContain("\"Studio\"", source);
    }
}
