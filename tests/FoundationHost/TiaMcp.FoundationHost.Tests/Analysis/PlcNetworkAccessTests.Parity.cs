using System.Text.Json;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Engine.Tests.Shared;
using Xunit;

public sealed partial class PlcNetworkAccessTests
{
    private static string Root => TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    private const string Fixtures = "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Fixtures/";
    private const string Templates = "content/templates/mcp-full-e2e-verify/";
    private const string TagTable = Templates + "import/MCP_E2E_Tags.xml";

    private static IEnumerable<(string File, string Key)> ParitySources()
    {
        foreach (var name in new[] { "MCPVerify_FB_LAD_v3", "MCPVerify_FC_LAD", "MCPVerify_FC_LAD_v2", "MCPVerify_FC_LAD_v3", "MCPVerify_FC_SCL_E2E" })
            yield return (Path.Combine(Root, Templates + "plc/blocks/" + name + ".xml"), "Templates/" + name);
        yield return (Path.Combine(Root, TagTable), "Templates/MCP_E2E_Tags");
        yield return (Path.Combine(Root, "tests/FoundationHost/TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange/tags-v21.xml"), "TableExchange/tags-v21");
        foreach (string folder in new[] { Fixtures + "LadRung", "tests/KeptCode/TiaMcp.KeptCode.Tests/Fixtures/VerifiedImport" })
        {
            string source = Path.Combine(Root, folder);
            foreach (string file in Directory.GetFiles(source, "*.xml", SearchOption.AllDirectories))
                yield return (file, Path.Combine(Path.GetFileName(source), Path.ChangeExtension(Path.GetRelativePath(source, file), null)));
        }
    }

    [Fact]
    public void Real_format_causal_trace_matches_the_original_parser_byte_for_byte()
    {
        string directory = Directory.CreateTempSubdirectory("causal-parity-").FullName;
        string goldenRoot = Path.GetFullPath(Path.Combine(Root, Fixtures + "CausalTraceParity"));
        bool capture = Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1";
        var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" };
        try
        {
            var expectedFiles = new List<string>();
            foreach (var (file, key) in ParitySources())
            {
                string copy = Path.Combine(directory, Path.GetFileName(file));
                File.Copy(file, copy, true);
                var tags = XDocument.Load(copy).Descendants().Where(e => e.Name.LocalName == "Symbol")
                    .Select(e => string.Join(".", e.Elements().Where(c => c.Name.LocalName == "Component").Select(c => (string?)c.Attribute("Name"))))
                    .Where(tag => tag.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(tag => tag, StringComparer.Ordinal).DefaultIfEmpty("Probe");
                var traces = tags.Select(tag => PlcCausalTraceParser.AnalyzeXmlFileForTest(copy, tag));
                byte[] actual = JsonSerializer.SerializeToUtf8Bytes(traces, options);
                string golden = Path.GetFullPath(Path.Combine(goldenRoot, key + ".json"));
                expectedFiles.Add(golden);
                if (capture)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
                    File.WriteAllBytes(golden, actual);
                }
                Assert.True(File.ReadAllBytes(golden).SequenceEqual(actual), key);
            }
            Assert.Equal(expectedFiles.Order(StringComparer.Ordinal),
                Directory.GetFiles(goldenRoot, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
            if (capture) Assert.Fail("Captured causal trace goldens. Unset TIA_MCP_UPDATE_GOLDEN and verify the original bytes.");
        }
        finally { Directory.Delete(directory, true); }
    }
}
