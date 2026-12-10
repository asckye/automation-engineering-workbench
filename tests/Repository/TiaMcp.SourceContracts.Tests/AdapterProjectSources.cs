using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4E-2: one parameterised adapter project replaces the eight version projects.
public sealed class AdapterProjectSources
{
    private const string Project = "src/Adapters/TiaMcp.Adapter.csproj";
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);

    [Fact]
    public void The_single_adapter_project_is_the_only_adapter_project()
    {
        var adapters = Path.Combine(Root, "src", "Adapters");
        Assert.Empty(Directory.EnumerateDirectories(adapters, "V*"));
        var projects = Directory.EnumerateFiles(adapters, "*.csproj", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part is "bin" or "obj")).ToArray();
        Assert.Equal(new[] { Project }, projects);
    }

    [Fact]
    public void Every_traversal_adapter_row_names_the_single_project_once_per_release()
    {
        var keys = XDocument.Load(Path.Combine(Root, "eng/msbuild/TiaReleases.props")).Descendants("TiaRelease")
            .Select(row => (string)row.Attribute("Include")!).ToArray();
        Assert.Equal(8, keys.Length);
        var rows = XDocument.Load(Path.Combine(Root, "eng/msbuild/TiaReleases.proj")).Descendants("TiaReleaseProject")
            .Where(row => (string?)row.Attribute("Kind") == "Adapter").ToArray();
        Assert.All(rows, row => Assert.Equal("$(_TiaReleaseRoot)" + Project, (string?)row.Attribute("Include")));
        Assert.Equal(keys, rows.Select(row => (string)row.Attribute("TiaReleaseKey")!));
    }

    [Fact]
    public void Without_properties_the_adapter_project_is_release_21()
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, WorkingDirectory = Root };
        foreach (var argument in new[] { "msbuild", Path.Combine(Root, Project), "-nologo", "-nodeReuse:false",
            "-getProperty:AssemblyName", "-getProperty:AdapterReleaseKey", "-getProperty:TiaReleaseKey" }) start.ArgumentList.Add(argument);
        var process = ProcessDeadline.Capture(start, 120000);
        Assert.True(process.ExitCode == 0, Project + " evaluation failed: " + process.StandardError);
        var properties = JsonNode.Parse(process.StandardOutput)!["Properties"]!;
        // The InternalsVisibleTo identity in src/Adapters.Contracts/AssemblyInfo.cs.
        Assert.Equal("TiaMcp.Adapter.21", (string?)properties["AssemblyName"]);
        Assert.Equal("21", (string?)properties["AdapterReleaseKey"]);
        Assert.Equal("21", (string?)properties["TiaReleaseKey"]);
    }
}
