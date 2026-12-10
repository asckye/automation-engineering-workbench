using System.Text.Json.Nodes;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-5D: product sources are compiled once, so no project needs an extern alias to tell two copies apart.
public sealed class TestAliasSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    // Built from parts so this contract does not name the removed alias itself.
    private static readonly string WorkbenchLogicAlias = "Plc" + "Rendering";

    private static readonly string[] ProcessHelpers = ["Shared/LocalProcess.cs", "Shared/ProcessArguments.cs"];

    private static IEnumerable<string> Files(string directory, params string[] patterns) =>
        patterns.SelectMany(pattern => Directory.EnumerateFiles(Path.Combine(Root, directory), pattern, SearchOption.AllDirectories))
            .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part is "bin" or "obj"));

    // Evaluated through MSBuild for every target framework, so a link that a props or targets import adds is seen too.
    private static string[] CompiledSources(string project)
    {
        JsonNode Evaluate(params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, WorkingDirectory = Root };
            foreach (var argument in new[] { "msbuild", Path.Combine(Root, project), "-nologo", "-nodeReuse:false" }.Concat(arguments))
                start.ArgumentList.Add(argument);
            var process = ProcessDeadline.Capture(start, 120000);
            Assert.True(process.ExitCode == 0, project + " evaluation failed: " + process.StandardError + process.StandardOutput);
            return JsonNode.Parse(process.StandardOutput)!;
        }
        // Two properties keep the output JSON (one property prints its bare value).
        var outer = Evaluate("-getProperty:TargetFrameworks", "-getProperty:TargetFramework")["Properties"]!;
        var frameworks = ((string?)outer["TargetFrameworks"] is { Length: > 0 } list ? list : (string?)outer["TargetFramework"] ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(frameworks);
        return frameworks.SelectMany(framework => Evaluate("-p:TargetFramework=" + framework, "-getItem:Compile")["Items"]!["Compile"]!
                .AsArray().Select(item => Path.GetRelativePath(Root, (string)item!["FullPath"]!).Replace('\\', '/')))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void No_project_or_source_declares_the_workbench_logic_alias()
    {
        var offenders = new[] { "src", "tests", "eng" }
            .SelectMany(directory => Files(directory, "*.cs", "*.csproj", "*.props", "*.targets"))
            .Where(path => File.ReadAllText(Path.Combine(Root, path)).Contains(WorkbenchLogicAlias, StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_process_helpers_are_compiled_by_core_protocol_and_not_by_logic_or_workbench_core()
    {
        foreach (string helper in ProcessHelpers)
        {
            Assert.Contains("src/" + helper, CompiledSources("src/Core/Protocol/TiaMcp.Core.Protocol.csproj"));
            Assert.DoesNotContain("src/" + helper, CompiledSources("src/Logic/TiaMcp.Logic.csproj"));
            Assert.DoesNotContain("src/" + helper, CompiledSources("src/Workbench/Core/TiaOpenness.Core.csproj"));
        }
    }
}
