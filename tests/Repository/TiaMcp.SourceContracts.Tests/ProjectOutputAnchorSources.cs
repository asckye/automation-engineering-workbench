using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6C-1: development output folders are named in one table per layer: BundleLayout (product), ProjectOutputs (eng/),
// TestPaths (tests). Every other artifacts/bin/obj path literal is an allow-listed, counted exception with a reason. ARCH-6C-2 moved
// every project to artifacts/bin|obj/<ArtifactsProjectName>/<pivot>; the detector learned the artifacts segment.
public sealed class ProjectOutputAnchorSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    // The three tables, each with its exact count: a new bin/obj literal elsewhere in a table file fails as well.
    private static readonly Dictionary<string, int> Tables = new(StringComparer.Ordinal)
    {
        ["src/Core/Protocol/Locations/BundleLayout.cs"] = 2,
        ["eng/common/TiaMcp.BuildCommon/ProjectOutputs.cs"] = 2,
        ["tests/Shared/TestPaths.cs"] = 2,
    };

    // Reasons for the allow-list rows below.
    private const string MSBuild = "MSBuild definition of the artifacts outputs (ArtifactsOutput.props, release pivots, weaver and fixture paths) "
        + "or a glob exclusion of project bin/obj folders left by builds before 6C-2 (kept until 6D)";
    private const string Layout = "BundleLayout test input: the development artifacts layout, or the retired project bin layout as a negative input";
    private const string Expected = "independent expected value of an assertion; stays a literal so the check does not reuse the table it checks";
    private const string Synthetic = "synthetic tree or throwaway project the test builds itself (under bin-build/ it keeps the SDK bin/obj, "
        + "ArtifactsOutput.props), not a repository project output";
    private const string Data = "recorded reply text or a foreign install path, not a repository project output";
    private const string PythonDefault = "standalone default of a Python check; release-tool callers pass the path computed by ProjectOutputs";
    private const string Probe = "throwaway probe project built in a temporary folder outside the repository (SDK default output)";
    private const string Runfile = "dotnet run-file cache layout, owned by the SDK outside the repository";
    private const string PathMap = "PathMap virtual source root /_/obj, not a folder on disk";
    private const string Usage = "usage text of wrap-long-lines";
    private const string Retired = "retired src/Engine output used as a negative input";
    private const string Self = "this contract's detector vectors and table pins";
    private const string FrozenRecording = "frozen recording: the development host folder inside engine-cli.json, mapped to the current output";

    private static readonly Dictionary<string, (int Count, string Reason)> Allowed = new(StringComparer.Ordinal)
    {
        ["eng/msbuild/ArtifactsOutput.props"] = (8, MSBuild),
        ["eng/msbuild/ReproducibleBuild.props"] = (1, PathMap),
        ["eng/msbuild/CodeAnalysis.props"] = (1, MSBuild),
        ["eng/release/Gate/DotnetSuiteSelfTests.cs"] = (1, Synthetic),
        ["eng/release/StaticChecks/AnalyzerWarnings.cs"] = (1, Runfile),
        ["eng/release/StaticChecks/WrapLongLines.Check.cs"] = (2, Usage),
        ["eng/scripts/checks/Test-ReleaseApprovalGate.py"] = (4, PythonDefault),
        ["eng/scripts/checks/Test-RelocatedBundle.py"] = (1, Probe),
        ["eng/scripts/checks/Test-ResourceDiscovery.py"] = (2, PythonDefault),
        ["src/Openness/Adapters/TiaMcp.Adapter.csproj"] = (2, MSBuild),
        ["src/Openness/Adapters/build/Adapter.Common.props"] = (4, MSBuild),
        ["src/Openness/PlcWorker/Directory.Build.props"] = (2, MSBuild),
        ["src/Openness/PlcWorker/TiaMcp.PlcWorker.csproj"] = (2, MSBuild),
        ["tests/Host/TiaMcp.FoundationHost.Tests/Host/BundleRootTests.cs"] = (2, Layout),
        ["tests/Host/TiaMcp.FoundationHost.Tests/Host/HostCliTests.cs"] = (1, FrozenRecording),
        ["tests/Host/TiaMcp.FoundationHost.Tests/HostPorts/B1HostPortsTests.cs"] = (1, Retired),
        ["tests/Host/TiaMcp.FoundationHost.Tests/Outcomes/HonestWriteOutcomeTests.cs"] = (2, Data),
        ["tests/Host/TiaMcp.FoundationHost.Tests/Transport/WorkbenchControlHostTests.cs"] = (3, Expected),
        ["tests/Host/TiaMcp.Harness.Tests/TiaMcp.Harness.Tests.csproj"] = (1, MSBuild),
        ["tests/Host/TiaMcp.PromptRegistration.Tests/TiaMcp.PromptRegistration.Tests.csproj"] = (1, MSBuild),
        ["tests/Openness/TiaMcp.NativeCallDiagnostics.Tests/TiaMcp.NativeCallDiagnostics.Tests.csproj"] = (2, MSBuild),
        ["tests/Openness/TiaMcp.Offline.Tests/BundleLayoutTests.cs"] = (48, Layout),
        ["tests/Openness/TiaMcp.Offline.Tests/EngineBundleLayoutTests.cs"] = (9, Layout),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/AnalyzerWarningTests.cs"] = (10, Synthetic),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/MergeCheckTests.cs"] = (4, Expected),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/PlainReleaseTests.cs"] = (1, Synthetic),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/PrepareChecksTests.cs"] = (3, Expected),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/PrepareTests.cs"] = (1, Synthetic),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/RatchetPolicyTests.cs"] = (2, Synthetic),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/ReleaseSingleStageTests.cs"] = (2, Expected),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/ReviewRoundTwoTests.cs"] = (4, Synthetic),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/StaticPolicyTests.cs"] = (3, Data),
        ["tests/Release/TiaMcp.ReleaseTool.Tests/WrapLongLinesTests.cs"] = (4, Synthetic),
        ["tests/Repository/TiaMcp.SourceContracts.Tests/AdapterSourceListTests.cs"] = (1, Synthetic),
        ["tests/Repository/TiaMcp.SourceContracts.Tests/ProjectOutputAnchorSources.cs"] = (39, Self),
        ["tests/TestFixtures/TiaMcp.Offline.Fixtures/BundleLayoutData.cs"] = (11, Layout),
        ["tests/Tooling/TiaMcp.Updater.Tests/InstallRootLayoutTests.cs"] = (4, Layout),
        ["tests/Tooling/TiaMcp.Updater.Tests/UpdaterTests.cs"] = (3, Synthetic),
        ["tests/Workbench/TiaOpenness.Configuration.Tests/Tests.cs"] = (2, Layout),
        ["tests/Workbench/TiaOpenness.Core.Tests/StudioBundleLayoutTests.cs"] = (14, Layout),
        ["tests/Workbench/TiaOpenness.Core.Tests/WorkbenchEnvironmentChecksTests.cs"] = (2, Data),
        ["tests/Workbench/TiaOpenness.Gui.Tests/StudioBundleLayoutTests.cs"] = (4, Layout),
        ["tests/Workbench/TiaOpenness.Gui.Tests/TiaOpenness.Gui.Tests.csproj"] = (2, MSBuild),
    };

    // A bin or obj path segment, and the artifacts segment directly before one ("artifacts" alone is also a generation-domain word);
    // the Unix system paths /bin/sh and /usr/bin/... are not project outputs.
    private static readonly Regex Segment = new(@"(?<![A-Za-z0-9_.\-])(?:(?:bin|obj)(?=[/\\""'<;,)*\s]|$)"
        + @"|artifacts(?=(?:[/\\]|[""']\s*,\s*[""']|'\s*/\s*')(?:bin|obj)(?![A-Za-z0-9_.\-])))", RegexOptions.Multiline);

    internal static int Count(string text) => Segment.Matches(text).Count(match =>
        !text[..match.Index].EndsWith("/usr/", StringComparison.Ordinal) && !text[match.Index..].StartsWith("bin/sh", StringComparison.Ordinal));

    // C# counts string literals only (comments describe layouts to readers); Python and MSBuild files count every line.
    internal static int CountFile(string path, string text) => path.EndsWith(".cs", StringComparison.Ordinal)
        ? new CSharpLexer(text).Scan().Tokens.Where(token => token.Kind == "literal").Sum(token => Count(token.Value))
        : Count(text);

    // Tracked and new (untracked, not ignored) files, so a branch cannot add an anchor before its first commit.
    private static IEnumerable<string> Files()
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = Root, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var argument in new[] { "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "*.cs", "*.py", "*.csproj", "*.props",
            "*.targets" }) start.ArgumentList.Add(argument);
        using var git = System.Diagnostics.Process.Start(start)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)
            .Where(path => File.Exists(Path.Combine(Root, path)));
    }

    private static Dictionary<string, int> Findings() => Files()
        .Where(path => !path.Contains('/') || path.StartsWith("src/", StringComparison.Ordinal) || path.StartsWith("eng/", StringComparison.Ordinal)
            || path.StartsWith("tests/", StringComparison.Ordinal) || path.StartsWith("content/scripts/", StringComparison.Ordinal))
        .Where(path => !Tables.ContainsKey(path))
        .Select(path => (Path: path, Count: CountFile(path, File.ReadAllText(Path.Combine(Root, path)))))
        .Where(row => row.Count > 0).ToDictionary(row => row.Path, row => row.Count, StringComparer.Ordinal);

    [Fact]
    public void Development_output_folders_are_named_only_in_the_three_tables()
    {
        var findings = Findings();
        var unexpected = findings.Where(pair => !Allowed.TryGetValue(pair.Key, out var allowed) || allowed.Count != pair.Value)
            .Select(pair => pair.Key + ": " + pair.Value + " bin/obj path literal(s)" + (Allowed.TryGetValue(pair.Key, out var allowed)
                ? " (allow-listed " + allowed.Count + ")" : "")).ToArray();
        var stale = Allowed.Keys.Where(path => !findings.ContainsKey(path)).ToArray();
        Assert.True(unexpected.Length == 0 && stale.Length == 0, "Route development output paths through BundleLayout, ProjectOutputs or TestPaths."
            + "\nUnexpected: " + string.Join("\n  ", unexpected) + "\nStale allow-list rows: " + string.Join(", ", stale));
    }

    [Fact]
    public void Every_allow_list_row_has_a_reason()
    {
        Assert.All(Allowed, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value.Reason), pair.Key));
    }

    [Fact]
    public void Each_table_names_the_output_folder_and_the_others_use_it()
    {
        foreach (var (table, count) in Tables)
            Assert.True(CountFile(table, File.ReadAllText(Path.Combine(Root, table))) == count,
                table + ": expected exactly " + count + " bin/obj path literal(s), found " + CountFile(table, File.ReadAllText(Path.Combine(Root, table))));
        Assert.Equal("artifacts/bin/TiaMcp.FoundationHost/release", ProjectOutputs.FoundationHost);
        Assert.Equal("artifacts/bin/TiaMcp.PlcWorker.21/release", ProjectOutputs.PlcWorker("21"));
        Assert.Equal("artifacts/bin/TiaMcp.WorkerChannel/debug_net48", ProjectOutputs.Directory("TiaMcp.WorkerChannel", "Debug", "net48"));
        Assert.Equal(ProjectOutputs.FoundationHost, TiaMcp.Tests.Shared.TestPaths.ProjectOutput("TiaMcp.FoundationHost", "Release"));
        Assert.Equal(ProjectOutputs.PlcWorker("21"), TiaMcp.Tests.Shared.TestPaths.ReleaseOutput("TiaMcp.PlcWorker", "21", "Release"));
        Assert.Equal(ProjectOutputs.Directory("TiaMcp.WorkerChannel", "Debug", "net48"),
            TiaMcp.Tests.Shared.TestPaths.MultiTargetOutput("TiaMcp.WorkerChannel", "Debug", "net48"));
        Assert.Equal(ProjectOutputs.PlcWorker("21", "F:/fixtures/sdk"),
            TiaMcp.Tests.Shared.TestPaths.ReleaseOutputUnder("F:/fixtures/sdk/", "TiaMcp.PlcWorker", "21", "Release"));
        Assert.All(new[] { "artifacts", "bin", "obj" },
            name => Assert.True(ProjectOutputs.IsOutputFolder(name) && TiaMcp.Tests.Shared.TestPaths.IsOutputFolder(name)));
        Assert.All(new[] { "bin-v20", "bin-build", "Bin", "objects", "Artifacts", "artifacts-v20" },
            name => Assert.False(ProjectOutputs.IsOutputFolder(name) || TiaMcp.Tests.Shared.TestPaths.IsOutputFolder(name), name));
    }

    [Theory]
    [InlineData("\"src/Host/FoundationHost/bin/Release/net10.0\"", 1)]
    [InlineData("Path.Combine(root, \"bin\", \"Release\")", 1)]
    [InlineData("part is \"bin\" or \"obj\"", 2)]
    [InlineData("@\"C:\\Program Files\\App\\bin\\App.exe\"", 1)]
    [InlineData("<BaseOutputPath>$(MSBuildThisFileDirectory)bin/$(TiaReleaseKey)/</BaseOutputPath>", 1)]
    [InlineData("work / 'bin' / 'Release'", 1)]
    [InlineData("<Folder>bin</Folder>", 1)]
    [InlineData("Exclude=\"bin;obj\" Include=\"obj,bin)*\" bin obj", 6)]
    [InlineData("\"bin-build/merge-check\", \"obj-v20\", \"binary\", \"robj/\"", 0)]
    [InlineData("\"artifacts/bin/TiaMcp.FoundationHost/release\"", 2)]
    [InlineData("Path.Combine(root, \"artifacts\", \"bin\") root / 'artifacts' / 'obj' / name", 4)]
    [InlineData("$(ArtifactsPath) ArtifactsFolder upload-artifacts \"artifacts-v20\" \"artifacts\" artifacts/binary \"artifacts/staging\"", 0)]
    [InlineData("\"#!/usr/bin/env dotnet\", \"/bin/sh\", \"#!/bin/sh\\necho\", \"/usr/bin/mkfifo\"", 0)]
    public void The_detector_counts_project_output_segments(string text, int expected)
    {
        Assert.Equal(expected, Count(text));
    }
}
