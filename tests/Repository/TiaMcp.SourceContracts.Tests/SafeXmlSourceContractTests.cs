using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

public sealed class SafeXmlSourceContractTests
{
    [Fact]
    public void Linq_to_xml_uses_safe_parsers_and_readers()
    {
        string src = Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src");
        var findings = new List<string>();
        int scanned = 0;
        foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string path = Path.GetRelativePath(src, file).Replace('\\', '/');
            if (path == "Adapters.Contracts/SafeXml.cs" || path.Split('/').Any(part => part is "bin" or "obj")) continue;
            string source = File.ReadAllText(file);
            scanned++;
            bool safeReader = Regex.IsMatch(source, @"\b(?:DtdProcessing\s*\.\s*Prohibit\b|SafeXml\s*\.\s*Open\s*\()");
            foreach (Match call in Regex.Matches(source, @"\b(?:XDocument|XElement)\s*\.\s*(Parse|Load)\s*\("))
                if (call.Groups[1].Value == "Parse" || !safeReader)
                    findings.Add($"{path}  {call.Value}");
        }
        Assert.True(scanned > 0, "Expected at least one production C# file to scan.");
        Assert.Empty(findings);
    }
}
