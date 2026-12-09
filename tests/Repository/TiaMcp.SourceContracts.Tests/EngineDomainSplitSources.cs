using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-4 (ADR 0056 stage 4): each moved partial file declares its domain class and no longer a part of the foundation engine.
// Every 4B-4D step adds its rows (plan section 4, recipe R7a).
public sealed class EngineDomainSplitSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static string Native(string file) => File.ReadAllText(Path.Combine(Root, "src", "Adapters", "Native", file));

    [Theory]
    [InlineData("Hmi/HmiEngineeringSteps.cs", "EngineeringSteps")]
    [InlineData("Engineering/EngineeringSteps.cs", "EngineeringSteps")]
    [InlineData("Plc/PlcSessionPort.cs", "PlcSessionPort")]
    [InlineData("Plc/PlcOrganisationWorker.Paths.cs", "PlcSessionPort")]
    [InlineData("Plc/PlcOrganisationWorker.Services.cs", "PlcSessionPort")]
    public void Moved_file_declares_its_domain_class_only(string file, string type)
    {
        string source = Native(file);
        Assert.Matches(@"\bpartial\s+class\s+" + type + @"\b", source);
        Assert.DoesNotMatch(@"\bpartial\s+class\s+PlcFoundationEngine\b", source);
    }

    [Fact]
    public void No_source_declares_the_nested_organisation_session()
    {
        var declarations = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bclass\s+OrganisationSession\b"))
            .Select(file => Path.GetRelativePath(Root, file)).ToArray();
        Assert.Empty(declarations);
    }
}
