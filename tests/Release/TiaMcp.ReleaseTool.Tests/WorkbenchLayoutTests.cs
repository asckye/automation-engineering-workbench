using System.Text.Json.Nodes;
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
            if (relative.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)) continue;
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
        var literals = HardCodedPaths(root, "eng/release", "src/Workbench/").ToList();
        Assert.NotEmpty(literals);
        Assert.Empty(literals.Where(item => !tracked.Contains(item.Path)).Select(item => item.File + ": " + item.Path));
        Assert.Empty(HardCodedPaths(root, "eng/release", "src/Studio/").Select(item => item.File + ": " + item.Path));
    }

    [Fact]
    public void Moved_build_helpers_are_tracked_under_eng_and_nothing_still_names_the_old_build_tools_paths()
    {
        string root = Root;
        var tracked = Tracked(root);
        foreach (var moved in new[] { "eng/common/TiaMcp.BuildCommon/TiaMcp.BuildCommon.csproj", "eng/native-call-weaver/NativeCallWeaver.csproj",
            "eng/native-call-weaver/Weaver.cs", "eng/assets/AppIcon.ico", "eng/bundled-dotnet.json", "eng/TiaPortalOpenness.Offline.slnf",
            "eng/release/TiaMcp.ReleaseTool.csproj", "eng/release/Program.cs", "eng/release/dead-reference-policy.json",
            "eng/release/prerelease-translations.json", CheckChangeApprovals.RelativePath, AnalyzerWarnings.BaselinePath, PrereleaseNotes.TranslationsPath })
            Assert.Contains(moved, tracked);
        // The release tool keeps only its entry point and the shared hash helper at the root; the rest sits in the five folders.
        Assert.Equal(["eng/release/FileHash.cs", "eng/release/Program.cs"], tracked
            .Where(path => path.StartsWith("eng/release/", StringComparison.Ordinal) && path.EndsWith(".cs", StringComparison.Ordinal)
                && !path[12..].Contains('/')).Order(StringComparer.Ordinal));
        foreach (var folder in new[] { "Gate", "Packaging", "StaticChecks", "Generators", "Scorecard" })
            Assert.Contains(tracked, path => path.StartsWith("eng/release/" + folder + "/", StringComparison.Ordinal));
        // The old folder name is assembled here so that this file does not match itself.
        string old = "build" + "-tools";
        Assert.DoesNotContain(tracked, path => path.StartsWith(old + "/", StringComparison.Ordinal));
        var engLiterals = HardCodedPaths(root, "eng/release", "eng/").ToList();
        Assert.Contains(engLiterals, item => item.Path == "eng/bundled-dotnet.json" && item.File.EndsWith("/PrepareContents.cs", StringComparison.Ordinal));
        Assert.Contains(engLiterals, item => item.Path == "eng/bundled-dotnet.json" && item.File.EndsWith("/PrepareBuild.cs", StringComparison.Ordinal));
        Assert.Contains(engLiterals, item => item.Path == "eng/TiaPortalOpenness.Offline.slnf"
            && item.File.EndsWith("/DeveloperBuilds.cs", StringComparison.Ordinal));
        Assert.Contains(engLiterals, item => item.Path == CheckChangeApprovals.RelativePath);
        Assert.Contains(engLiterals, item => item.Path == "eng/release/TiaMcp.ReleaseTool.csproj");
        Assert.Empty(engLiterals.Where(item => !tracked.Contains(item.Path)).Select(item => item.File + ": " + item.Path));
        // History that keeps the old name on purpose: the approval ledger, archived docs and task records, the delivery policy's
        // legacy-cleanup prefix (it removes the folder from old installs), a captured list of real master commit subjects and the
        // approval audit's one legacy ledger path (it reads revisions from before the move).
        var history = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [PackageMap.Load(root).ToSource(DeliveryRules.PolicyPath)] = 1,
            ["eng/release/StaticChecks/CheckChangeApprovals.cs"] = 1,
            ["tests/Release/TiaMcp.ReleaseTool.Tests/Vectors/Scorecard/review-subjects.txt"] = 1,
            // The progress log and ADR 0056 are dated records that describe the move itself; the counts are frozen at the move,
            // so new entries there (and every other decision record) must not name the old path.
            ["docs/plan/progress.md"] = 4,
            ["docs/standards/decisions/0056-architecture-blueprint-refactor.md"] = 1
        };
        var prefixes = JsonNode.Parse(File.ReadAllText(DeliveryRules.PolicyFile(root)))!["legacyCleanup"]!["prefixes"]!.AsArray();
        Assert.Contains(old + "/", prefixes.Select(prefix => (string?)prefix));
        var offenders = new List<string>();
        foreach (var path in tracked)
        {
            if (path.StartsWith("docs/archive/", StringComparison.Ordinal) || path.StartsWith("bin-build/", StringComparison.Ordinal)
                || path == CheckChangeApprovals.RelativePath) continue;
            string full = Path.Combine(root, path);
            if (!File.Exists(full)) continue;
            string text = File.ReadAllText(full, System.Text.Encoding.Latin1);
            int count = Regex.Matches(text, Regex.Escape(old), RegexOptions.IgnoreCase).Count;
            if (count > history.GetValueOrDefault(path)) offenders.Add(path + " (" + count + ")");
        }
        Assert.Empty(offenders);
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
    [InlineData("src/Tooling/Updater/Updater.cs")]
    public void Runtime_anchors_into_the_workbench_name_tracked_files_or_folders(string file)
    {
        string root = Root;
        var tracked = Tracked(root);
        string source = File.ReadAllText(Path.Combine(root, file));
        var anchors = new List<string>();
        foreach (Match match in Regex.Matches(source, "\"(src/Workbench/[^\"]*)\""))
            anchors.Add(match.Groups[1].Value.Split("/" + ProjectOutputs.OutputFolder)[0].TrimEnd('/'));
        foreach (Match match in Regex.Matches(source, @"""src""\s*,\s*""Workbench""(?:\s*,\s*""[^""]+"")*"))
            anchors.Add(string.Join("/", Regex.Matches(match.Value, @"""([^""]+)""").Select(part => part.Groups[1].Value)));
        Assert.NotEmpty(anchors);
        Assert.All(anchors, anchor => Assert.True(tracked.Contains(anchor)
            || tracked.Any(path => path.StartsWith(anchor + "/", StringComparison.Ordinal)), file + ": " + anchor));
        Assert.DoesNotContain("src/Studio", source);
        Assert.DoesNotContain("\"Studio\"", source);
    }
}
