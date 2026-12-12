using Xunit;
using static StlSourceAnalysisTests;
using TiaMcp.Logic.Siemens;

[Collection(BundleSelectionCollection.Name)]
public sealed class UnifiedScriptHintTests
{
    [Fact]
    public void Scanner_locates_original_tokens_and_names_only_reviewed_equivalents()
    {
        var hints = UnifiedScriptHints.Scan(File.ReadAllText(Fixture("legacy-leftovers.js")));
        Assert.Equal(new[] { "UJS001", "UJS001", "UJS002", "UJS003", "UJS004", "UJS005", "UJS005", "UJS006", "UJS007" },
            hints.Select(h => (string?)h!["rule"]));
        Assert.Equal(Enumerable.Range(2, 9), hints.Select(h => (int)h!["line"]!));
        Assert.Equal(new[] { 13, 1, 1, 1, 1, 1, 1, 1, 1 }, hints.Select(h => (int)h!["column"]!));
        Assert.Equal("Dim ", (string?)hints[8]!["match"]);
        Assert.Equal("Tags(\"Tank_Level\").Read()", (string?)hints[0]!["unifiedEquivalent"]);
        Assert.Equal("documented", (string?)hints[0]!["equivalentStatus"]);
        Assert.Null(hints[1]!["unifiedEquivalent"]);
        Assert.Equal("none", (string?)hints[1]!["equivalentStatus"]);
        Assert.Empty(UnifiedScriptHints.Scan(File.ReadAllText(Fixture("unified-clean.js"))));
        Assert.Empty(UnifiedScriptHints.Scan("obj.document.x; ({ document: 1 });"));
    }

    [Fact]
    public void Template_expressions_scan_nested_code_and_preserve_source_positions()
    {
        const string source = """
            const s = `literal SmartTags("Hidden") \${SmartTags("Escaped")}
            ${ {value: `nested ${SmartTags("Speed")} SmartTags("Hidden")`, brace: "}"} /* } */ }
            ${SmartTags("Cnt")++} SmartTags("Hidden")`;
            """;
        var hints = UnifiedScriptHints.Scan(source);
        Assert.Equal(2, hints.Count);
        string[] lines = source.Split('\n');
        foreach (var (index, expression) in new[] { (0, "SmartTags(\"Speed\")"), (1, "SmartTags(\"Cnt\")++") })
        {
            var plain = Assert.Single(UnifiedScriptHints.Scan(expression))!;
            var nested = hints[index]!;
            Assert.Equal(index + 2, (int?)nested["line"]);
            Assert.Equal(lines[index + 1].IndexOf(expression, StringComparison.Ordinal) + 1, (int?)nested["column"]);
            foreach (string key in new[] { "rule", "match", "message", "unifiedEquivalent", "equivalentStatus" })
                Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(plain[key], nested[key]), key);
        }
    }

    [Theory]
    [InlineData("SmartTags(\"Cnt\") += 1")]
    [InlineData("SmartTags(\"Cnt\") -= 1")]
    [InlineData("SmartTags(\"Cnt\") *= 2")]
    [InlineData("SmartTags(\"Cnt\") /= 2")]
    [InlineData("SmartTags(\"Cnt\") %= 2")]
    [InlineData("SmartTags(\"Cnt\") &= 1")]
    [InlineData("SmartTags(\"Cnt\") |= 1")]
    [InlineData("SmartTags(\"Cnt\") ^= 1")]
    [InlineData("SmartTags(\"Cnt\") <<= 1")]
    [InlineData("SmartTags(\"Cnt\") >>= 1")]
    [InlineData("SmartTags(\"Cnt\") >>>= 1")]
    [InlineData("SmartTags(\"Cnt\") **= 2")]
    [InlineData("SmartTags(\"Cnt\") ??= 1")]
    [InlineData("SmartTags(\"Cnt\") &&= 1")]
    [InlineData("SmartTags(\"Cnt\") ||= 1")]
    [InlineData("SmartTags(\"Cnt\")++")]
    [InlineData("SmartTags(\"Cnt\")--")]
    [InlineData("++ /* before */ SmartTags(\"Cnt\")")]
    [InlineData("--SmartTags(\"Cnt\")")]
    [InlineData("++HMIRuntime.SmartTags(\"Cnt\")")]
    [InlineData("x = -- /* prefix */ HMIRuntime . /* member */ SmartTags(\"Cnt\")")]
    public void Updates_require_reading_and_writing_the_tag(string source)
    {
        var hint = Assert.Single(UnifiedScriptHints.Scan(source))!;
        Assert.Equal("UJS001", (string?)hint["rule"]);
        Assert.Equal("none", (string?)hint["equivalentStatus"]);
        Assert.Null(hint["unifiedEquivalent"]);
        Assert.Contains("read", (string)hint["message"]!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("writ", (string)hint["message"]!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Postfix_updates_in_the_previous_statement_leave_the_following_tag_read_intact()
    {
        foreach (string statement in new[] { "i++", "arr[i] /* postfix */ --", "(i)++ // next line" })
        {
            var hint = Assert.Single(UnifiedScriptHints.Scan(statement + "\nSmartTags(\"A\").Read()"))!;
            Assert.Equal("Tags(\"A\").Read()", (string?)hint["unifiedEquivalent"]);
            Assert.Equal(2, (int?)hint["line"]);
        }
    }

    [Fact]
    public void Scanner_handles_incomplete_and_arbitrary_text()
    {
        foreach (string input in new[] { "\"/* open", "/* open", "'abc", "`x", "" }) Assert.Empty(UnifiedScriptHints.Scan(input));
        char[] printable = Enumerable.Range(32, 95).Select(value => (char)value).ToArray();
        var text = System.Security.Cryptography.RandomNumberGenerator.GetString(printable, 102400);
        Assert.NotNull(UnifiedScriptHints.Scan(text));
    }

    [Fact]
    public async Task Offline_hints_are_advisory_even_for_invalid_JavaScript()
    {
        using var host = new DiscoveryFixture("21");
        var data = await Data(host, "AnalyzePlcSclSource", new { filePath = Fixture("legacy-leftovers.js"), language = "unifiedJs" });
        Assert.True((bool?)data["ok"]);
        Assert.True((bool?)data["hintOnly"]);
        Assert.Equal(9, (int?)data["findingCount"]);
        Assert.Equal(8, (int?)data["warnings"]);
        Assert.Equal(1, (int?)data["infos"]);
        var page = await Data(host, "AnalyzePlcSclSource", new { filePath = Fixture("legacy-leftovers.js"), language = "unifiedJs", limit = 1 });
        Assert.True((bool?)page["truncated"]);
        Assert.False((bool?)page["dataComplete"]);
        Assert.Equal(9, (int?)page["findingCount"]);
        Assert.Equal("var level = SmartTags(\"Tank_Level\");", (string?)Assert.Single(page["findings"]!.AsArray())!["text"]);
    }
}
