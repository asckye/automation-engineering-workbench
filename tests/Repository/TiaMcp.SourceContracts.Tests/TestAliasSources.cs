using System.Xml.Linq;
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

    private static string[] CompiledSources(string project)
    {
        string directory = Path.GetDirectoryName(Path.Combine(Root, project))!;
        return XDocument.Load(Path.Combine(Root, project)).Descendants("Compile")
            .SelectMany(item => ((string?)item.Attribute("Include") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Select(include => Path.GetRelativePath(Root, Path.GetFullPath(Path.Combine(directory, include))).Replace('\\', '/'))
            .ToArray();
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
