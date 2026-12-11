using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

public sealed class PlcSelectionSources
{
    [Theory]
    [InlineData("PlcArtifactExchange.cs")]
    [InlineData("PlcWatchTables.cs")]
    [InlineData("PlcTechnologyExchange.cs")]
    [InlineData("PlcB5LegacyDocuments.cs")]
    [InlineData("PlcOrganisationOperations.Native.cs")]
    [InlineData("PlcSessionPort.cs")]
    public void Files_with_a_selected_plc_never_call_the_reverse_lookup(string file)
    {
        string source = File.ReadAllText(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src", "Openness", "Adapters", "Native", "Plc", file));
        if (file == "PlcSessionPort.cs")
            source = Regex.Replace(source, @"\bpublic\s+string\s+PlcSoftwarePath\s*\(\s*PlcSoftware\s*\?\s+\w+\s*\)", "");
        Assert.DoesNotMatch(@"\bPlcSoftwarePath\s*\(", source);
    }

    [Fact]
    public void Resolved_plcs_use_the_path_from_the_same_selection()
    {
        string adapters = Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src", "Openness", "Adapters");
        const string reverse = @"\bPlcSoftwarePath\s*\(\s*";
        const string sessionLookup = @"_session\s*\.\s*(?:GetPlcSoftware|ResolvePlc)\s*\(";
        const string requestLookup = @"(?:\([^;{}]*?\)\s*\.\s*|\w+\s*\.\s*)?GetPlcSoftware\s*\(\s*request\s*\.\s*SoftwarePath\s*\)\s*\)";
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(adapters, "*.cs", SearchOption.AllDirectories))
        {
            string arguments = sessionLookup + "|" + requestLookup;
            if (Path.GetFileName(file) is "PlcWatchTables.cs" or "PlcTechnologyExchange.cs") arguments += @"|plc\s*\)";
            string source = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(source, reverse + "(?:" + arguments + ")"))
                violations.Add(Path.GetRelativePath(adapters, file) + ": " + match.Value);
        }
        Assert.Empty(violations);
    }
}
