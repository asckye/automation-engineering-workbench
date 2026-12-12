using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

// ARCH-3A-2: the workbench product projects analyse nullability and fail the build on it. The launcher is compiled by csc
// with /langversion:5 and has no project, so it is outside this contract; tests/Workbench imports the props but keeps its own setting.
public sealed class WorkbenchNullableTests
{
    private static string Workbench => Path.Combine(Repository.FindRoot(), "src", "Workbench");

    private static IEnumerable<string> ProductFiles(string pattern) => Directory.EnumerateFiles(Workbench, pattern, SearchOption.AllDirectories)
        .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder));

    [Fact]
    public void Every_workbench_project_evaluates_Nullable_enable_and_fails_on_nullable_warnings()
    {
        string root = Repository.FindRoot();
        var projects = ProductFiles("*.csproj").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["App", "Contracts", "Core"], projects.Select(path => Path.GetFileName(Path.GetDirectoryName(path)!)).ToArray());
        foreach (var project in projects)
        {
            var result = ProcessRunner.Run("dotnet", ["msbuild", project, "-nologo", "-getProperty:Nullable,WarningsAsErrors"], root,
                timeoutMilliseconds: 120000);
            ProcessRunner.RequireSuccess(result, project + " evaluation");
            var properties = JsonNode.Parse(result.StandardOutput)!["Properties"]!;
            Assert.True(properties["Nullable"]!.GetValue<string>() == "enable", project + " must evaluate Nullable=enable");
            Assert.Contains("nullable", properties["WarningsAsErrors"]!.GetValue<string>().Split(';'), StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void No_workbench_source_turns_nullable_analysis_off()
    {
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Workbench, "Launcher"), "*.csproj"));
        var offenders = ProductFiles("*.cs")
            .Where(path => Regex.IsMatch(File.ReadAllText(path), @"^\s*#nullable\s+disable", RegexOptions.Multiline))
            .Select(path => Path.GetRelativePath(Repository.FindRoot(), path)).ToArray();
        Assert.Empty(offenders);
    }
}
