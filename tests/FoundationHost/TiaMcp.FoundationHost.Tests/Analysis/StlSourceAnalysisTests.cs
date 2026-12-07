extern alias toolpipeline;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcpServer.ModelContextProtocol;
using TiaMcp.Engine.Tests.Shared;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class StlSourceAnalysisTests
{
    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Migration", name);

    internal static async Task<JsonObject> Data(DiscoveryFixture host, string tool, object args)
    {
        var response = await host.Call(tool, args);
        Assert.True((bool?)response["ok"], response["error"]?.ToJsonString());
        return Assert.IsType<JsonObject>(response["data"]);
    }

    public static IEnumerable<object[]> Releases => B3HostPortsTests.Releases;

    [Theory, MemberData(nameof(Releases))]
    public async Task Each_release_serves_the_language_enum_and_offline_migration_results(string release)
    {
        using var host = new DiscoveryFixture(release);
        var schema = host.Tools.Single(t => t.ProtocolTool.Name == "AnalyzePlcSclSource").ProtocolTool.InputSchema;
        var language = schema.GetProperty("properties").GetProperty("language");
        Assert.Equal(new[] { "scl", "stl", "unifiedJs" }, language.GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        var data = await Data(host, "AnalyzePlcSclSource", new { sourceText = "L 5", language = "stl" });
        Assert.Equal("fragment", (string?)data["stl"]!["blocks"]![0]!["type"]);
        var hints = await Data(host, "AnalyzePlcSclSource", new { sourceText = "alert('x')", language = "unifiedJs" });
        Assert.True((bool?)hints["hintOnly"]);
        var compared = await Data(host, "ComparePlcBlockDocuments", new { leftFilePath = Fixture("FB_Valve.awl"), rightFilePath = Fixture("FB_Valve.scl") });
        Assert.False((bool?)compared["signature"]!["compatible"]);
    }

    [Fact]
    public async Task German_and_international_sources_have_the_same_graph_and_risks()
    {
        using var host = new DiscoveryFixture("21");
        Task<JsonObject> Analyze(string name) => Data(host, "AnalyzePlcSclSource", new { filePath = Fixture(name), language = "stl" });
        var english = await Analyze("FB_Valve.awl");
        var german = await Analyze("FB_Valve_de.awl");
        Assert.Equal("german", (string?)german["mnemonics"]);
        var first = english["stl"]!;
        var second = german["stl"]!;
        Assert.True(JsonNode.DeepEquals(first["riskCounts"], second["riskCounts"]));
        Assert.True(JsonNode.DeepEquals(first["symbolLookup"], second["symbolLookup"]));
        Assert.True(JsonNode.DeepEquals(first["blocks"]![0]!["labels"], second["blocks"]![0]!["labels"]));
        var jumps = second["blocks"]![0]!["jumps"]!.AsArray();
        Assert.Equal(new[] { "SPBN", "SPBN", "SPB", "SPA", "LOOP" }, jumps.Select(j => (string?)j!["source"]));
        foreach (var j in jumps) j!["source"] = (string?)j["instruction"];
        Assert.True(JsonNode.DeepEquals(first["blocks"]![0]!["jumps"], jumps));
    }

    [Fact]
    public void German_operand_areas_identify_the_dialect_with_shared_instructions()
    {
        var data = new JsonObject();
        const string source = "O E 0.0\n= A 0.0\nL PEW 256";
        StlSourceAnalyzer.Analyze(source, "sourceText", () => new StlSourceAnalyzer.Symbols(), new MigrationFindings("", 10), data);
        Assert.Equal("german", (string?)data["mnemonics"]);
        Assert.Equal(new[] { "E 0.0", "A 0.0", "PEW 256" }, data["findings"]!.AsArray().Select(f => (string?)f!["operand"]));
        Assert.Equal(3, (int?)data["stl"]!["riskCounts"]!["absoluteAddress"]);
    }

    [Theory]
    [InlineData("S Z 1", "german", 1)]
    [InlineData("CALL \"Sub\" (In1 := PAW 64);", "german", 1)]
    [InlineData("AW2: JU AW2\nL \"PEW256\"\nL DB1.DBX0.0", "international", 1)]
    public void German_area_detection_uses_only_address_operands(string source, string dialect, int absoluteAddresses)
    {
        var data = new JsonObject();
        StlSourceAnalyzer.Analyze(source, "sourceText", () => new StlSourceAnalyzer.Symbols(), new MigrationFindings("", 10), data);
        Assert.Equal(dialect, (string?)data["mnemonics"]);
        Assert.Equal(absoluteAddresses, (int?)data["stl"]!["riskCounts"]!["absoluteAddress"]);
    }

    [Fact]
    public void Peripheral_address_uses_the_base_tag_and_retains_the_source_operand()
    {
        var data = new JsonObject();
        var symbols = new StlSourceAnalyzer.Symbols();
        symbols.Add("%IW64", "Speed");
        StlSourceAnalyzer.Analyze("L IW64:p", "sourceText", () => symbols, new MigrationFindings("", 10), data);
        var finding = Assert.Single(data["findings"]!.AsArray())!;
        Assert.Equal("IW64:p", (string?)finding["operand"]);
        Assert.Equal("Speed", (string?)finding["symbol"]);
        Assert.Equal(1, (int?)data["stl"]!["symbolLookup"]!["resolved"]);
    }

    [Fact]
    public void Calls_report_only_unquoted_absolute_instance_blocks()
    {
        const string source = """
            CALL "FB1", DB20
            CALL FB 1, DI20
            CALL "FB2", DB 20
            CALL "FB2", "DB20"
            CALL "FB2", DB20.Nested
            """;
        var data = new JsonObject();
        StlSourceAnalyzer.Analyze(source, "sourceText", () => new StlSourceAnalyzer.Symbols(), new MigrationFindings("", 10), data);
        Assert.Equal(new[] { ("DB20", 1), ("FB 1", 2), ("DI20", 2), ("DB 20", 3) },
            data["findings"]!.AsArray().Where(f => (string?)f!["rule"] == "STL007")
                .Select(f => ((string)f!["operand"]!, (int)f["line"]!)));
        Assert.Equal(new[] { "DB20", "DI20", "DB20", "DB20", "DB20.Nested" },
            data["stl"]!["blocks"]![0]!["calls"]!.AsArray().Select(c => (string?)c!["instance"]));
    }

    [Fact]
    public async Task Mixed_sources_and_unknown_language_name_the_rejected_parameter()
    {
        using var host = new DiscoveryFixture("21");
        async Task Invalid(object args, string parameter)
        {
            var result = await host.Call("AnalyzePlcSclSource", args);
            Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
            Assert.Equal("/" + parameter, (string?)result["error"]?["details"]?["parameter"]);
        }
        string filePath = Fixture("FB_Valve_mixed.awl");
        await Invalid(new { filePath, language = "stl" }, "filePath");
        await Invalid(new { sourceText = File.ReadAllText(filePath), language = "stl" }, "sourceText");
        await Invalid(new { sourceText = "A #Bit", language = "STL" }, "language");
        string missing = Fixture("missing.awl");
        await Invalid(new { filePath = missing, language = "STL" }, "language");
        var tools = new toolpipeline::TiaMcpServer.ModelContextProtocol.PlcDocumentationTools();
        var error = Assert.Throws<AdapterPreconditionException>(() => tools.LintPlcSclSource(filePath: missing, language: "STL"));
        Assert.Equal("language", error.ParamName);
    }

    [Fact]
    public void Mixed_mnemonics_are_rejected_before_symbol_lookup()
    {
        string source = File.ReadAllText(Fixture("FB_Valve_mixed.awl"));
        var error = Assert.Throws<AdapterPreconditionException>(() => StlSourceAnalyzer.Analyze(source, "filePath",
            () => throw new InvalidOperationException("Unexpected symbol lookup"), new MigrationFindings("", 1), new JsonObject()));
        Assert.Equal("filePath", error.ParamName);
    }

    [Fact]
    public async Task Findings_page_keeps_full_counts_and_supports_disabled_rules()
    {
        using var host = new DiscoveryFixture("21");
        string sourceText = File.ReadAllText(Fixture("FB_Valve.awl"));
        var page = await Data(host, "AnalyzePlcSclSource", new { sourceText, language = "stl", limit = 1 });
        Assert.Single(page["findings"]!.AsArray());
        Assert.Equal(17, (int?)page["findingCount"]);
        Assert.True((bool?)page["truncated"]);
        Assert.False((bool?)page["dataComplete"]);
        Assert.Equal("notRequested", (string?)page["stl"]!["symbolLookup"]!["status"]);
        Assert.Equal(4, (int?)page["stl"]!["riskCounts"]!["absoluteAddress"]);
        var filtered = await Data(host, "AnalyzePlcSclSource", new { sourceText, language = "stl", rules = new { disabled = new[] { "stl007" } } });
        Assert.Equal(13, (int?)filtered["findingCount"]);
        Assert.DoesNotContain(filtered["findings"]!.AsArray(), f => (string?)f!["rule"] == "STL007");
    }

    [Fact]
    public async Task Multi_block_fragment_and_parameterized_calls()
    {
        using var host = new DiscoveryFixture("21");
        Task<JsonObject> FileData(string name) => Data(host, "AnalyzePlcSclSource", new { filePath = Fixture(name), language = "stl" });
        var multi = await FileData("Multi.awl");
        var blocks = multi["stl"]!["blocks"]!.AsArray();
        Assert.Equal(new[] { "PlcStruct", "GlobalDB", "FC" }, blocks.Select(b => (string?)b!["type"]));
        Assert.All(blocks.Take(2), b => Assert.Empty(b!["networks"]!.AsArray()));
        Assert.Equal("XEND", (string?)Assert.Single(blocks[2]!["undefinedLabels"]!.AsArray()));
        Assert.Equal(new[] { "STL007", "STL010" }, multi["findings"]!.AsArray().Select(f => (string?)f!["rule"]));
        var jump = Assert.Single(blocks[2]!["jumps"]!.AsArray())!;
        Assert.Null(jump["targetLine"]);
        Assert.Null(jump["targetNetwork"]);

        string languages = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "reference/tool-examples/languages");
        string body = File.ReadAllText(Path.Combine(languages, "stl-boolean.txt"));
        var fragment = await Data(host, "AnalyzePlcSclSource", new { sourceText = body, language = "stl" });
        var anonymous = Assert.Single(fragment["stl"]!["blocks"]!.AsArray())!;
        Assert.Equal("fragment", (string?)anonymous["type"]);
        Assert.Equal(3, (int?)Assert.Single(anonymous["networks"]!.AsArray())!["statements"]);
        Assert.Empty(fragment["findings"]!.AsArray());
        const string wrappedBody = "\uFEFFBEGIN\nNETWORK\nTITLE = Fragment\nA #Enable\nEND_FUNCTION";
        var delimited = await Data(host, "AnalyzePlcSclSource", new { sourceText = wrappedBody, language = "stl" });
        Assert.Equal(1, (int?)delimited["stl"]!["blocks"]![0]!["networks"]![0]!["statements"]);

        var callData = await FileData("Call.awl");
        var caller = Assert.Single(callData["stl"]!["blocks"]!.AsArray())!;
        Assert.Equal("FC5", (string?)caller["name"]);
        Assert.Equal(5, (int?)caller["number"]);
        var call = Assert.Single(caller["calls"]!.AsArray())!;
        Assert.Equal(("CALL", "FB_Sub", "DB_Sub", 5), ((string?)call["kind"], (string?)call["name"], (string?)call["instance"], (int?)call["line"]));
        Assert.Equal("M10.0", (string?)Assert.Single(callData["findings"]!.AsArray())!["operand"]);

        var scl = File.ReadAllText(Path.Combine(languages, "FC_Add.scl"));
        var omitted = await Data(host, "AnalyzePlcSclSource", new { sourceText = scl });
        var explicitScl = await Data(host, "AnalyzePlcSclSource", new { sourceText = scl, language = "scl" });
        Assert.Equal(omitted.ToJsonString(), explicitScl.ToJsonString());
        Assert.False(explicitScl.ContainsKey("language"));
    }

    [Fact]
    public async Task Lookup_reads_only_sibling_tag_tables_and_keeps_ambiguous_names()
    {
        using var host = new DiscoveryFixture("21");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "Valve.awl");
            File.Copy(Fixture("FB_Valve.awl"), path);
            Task<JsonObject> Analyze() => Data(host, "AnalyzePlcSclSource", new { filePath = path, language = "stl" });
            File.WriteAllText(Path.Combine(directory.FullName, "bad.xml"), "<Document>");
            var empty = await Analyze();
            Assert.Equal("noTable", (string?)empty["stl"]!["symbolLookup"]!["status"]);
            Assert.Equal(1, (int?)empty["stl"]!["symbolLookup"]!["skippedFiles"]);
            File.Copy(Fixture("MCP_E2E_Tags.xml"), Path.Combine(directory.FullName, "original.xml"));
            string alias = File.ReadAllText(Fixture("MCP_E2E_Tags.xml")).Replace("StopPB", "StopAlias").Replace("%I0.1", "%E0.1");
            File.WriteAllText(Path.Combine(directory.FullName, "aliases.xml"), alias);
            var resolved = await Analyze();
            var lookup = resolved["stl"]!["symbolLookup"]!;
            Assert.Equal(1, (int?)lookup["ambiguous"]);
            Assert.Equal(1, (int?)lookup["resolved"]);
            Assert.Equal(new[] { "aliases.xml", "original.xml" }, lookup["tables"]!.AsArray().Select(t => (string?)t));
            var ambiguous = Assert.Single(resolved["findings"]!.AsArray(), f => f!["symbolCandidates"] != null)!;
            Assert.False(ambiguous.AsObject().ContainsKey("symbol"));
            Assert.Equal(new[] { "StopAlias", "StopPB" }, ambiguous["symbolCandidates"]!.AsArray().Select(n => (string?)n));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Multiline_calls_scan_parameter_operands_and_jumps_keep_the_first_label()
    {
        const string body = """
            FUNCTION_BLOCK FB 10
            BEGIN
            NETWORK
            Start: CALL "FB,Sub" , "DB(Sub)" (
                  In1 := MW12, Other := "Symbol,Tag",
                  In2 := W [AR1,P#0.0], Out1 =>
                       Q1.0 );
            NETWORK
            Start: JO Start;
            MCR(
            )MCR
            A STW
            UC FC 5
            END_FUNCTION_BLOCK
            """;
        using var host = new DiscoveryFixture("21");
        var data = await Data(host, "AnalyzePlcSclSource", new { sourceText = body, language = "stl" });
        var stl = data["stl"]!;
        var block = stl["blocks"]![0]!;
        Assert.Equal("FB10", (string?)block["name"]);
        Assert.Equal(10, (int?)block["number"]);
        Assert.Single(stl["notes"]!.AsArray());
        var jump = Assert.Single(block["jumps"]!.AsArray())!;
        Assert.Equal(4, (int?)jump["targetLine"]);
        Assert.True((bool?)jump["crossNetwork"]);
        Assert.Equal(new[] { "FB,Sub", "FC5" }, block["calls"]!.AsArray().Select(c => (string?)c!["name"]));
        Assert.Equal(2, (int?)block["riskCounts"]!["statusWord"]);
        Assert.Equal(2, (int?)block["riskCounts"]!["mcr"]);
        Assert.Equal(1, (int?)block["riskCounts"]!["addressRegister"]);
        Assert.Equal(0, (int?)block["riskCounts"]!["pointerLiteral"]);
        Assert.Equal(new[] { 5, 7, 13 }, data["findings"]!.AsArray().Where(f => (string?)f!["rule"] == "STL007").Select(f => (int)f!["line"]!));
    }

    [Fact]
    public async Task Address_shaped_jump_labels_resolve_without_operand_risks()
    {
        const string body = """
            T1: JU T1;
            C5: LOOP C5;
            MB1: JC MB1;
            JO MB1;
            JU T2;
            """;
        using var host = new DiscoveryFixture("21");
        var data = await Data(host, "AnalyzePlcSclSource", new { sourceText = body, language = "stl" });
        var stl = data["stl"]!;
        var block = stl["blocks"]![0]!;
        Assert.Equal(new int?[] { 1, 2, 3, 3, null }, block["jumps"]!.AsArray().Select(j => (int?)j!["targetLine"]));
        Assert.Equal("T2", (string?)Assert.Single(block["undefinedLabels"]!.AsArray()));
        Assert.Equal(0, (int?)block["riskCounts"]!["absoluteAddress"]);
        Assert.Equal(0, (int?)stl["symbolLookup"]!["eligible"]);
        Assert.Equal(new[] { ("STL008", "MB1"), ("STL010", "T2") },
            data["findings"]!.AsArray().Select(f => ((string)f!["rule"]!, (string)f["operand"]!)));
    }

    [Fact]
    public void Capped_graph_keeps_target_resolution_and_full_risk_counts()
    {
        var source = new System.Text.StringBuilder();
        for (int i = 0; i < 2001; i++) source.AppendLine($"L{i}: CALL FC 1;").AppendLine("JU L2000;");
        var data = new JsonObject();
        StlSourceAnalyzer.Analyze(source.ToString(), "sourceText", () => new StlSourceAnalyzer.Symbols(), new MigrationFindings("", 1), data);
        var block = data["stl"]!["blocks"]![0]!;
        foreach (string key in new[] { "labels", "calls", "jumps" }) Assert.Equal(2000, block[key]!.AsArray().Count);
        Assert.True((bool?)data["stl"]!["truncated"]);
        Assert.False((bool?)data["dataComplete"]);
        Assert.Empty(block["undefinedLabels"]!.AsArray());
        Assert.Equal(4001, (int?)block["jumps"]![0]!["targetLine"]);
        Assert.Equal(2001, (int?)block["riskCounts"]!["absoluteAddress"]);
    }

    [Fact]
    public async Task Valve_breakdown_preserves_file_locations_and_resolves_symbols()
    {
        using var host = new DiscoveryFixture("21");
        var data = await Data(host, "AnalyzePlcSclSource", new { filePath = Fixture("FB_Valve.awl"), language = "stl" });
        Assert.Equal("international", (string?)data["mnemonics"]);
        var stl = data["stl"]!;
        var block = Assert.Single(stl["blocks"]!.AsArray())!;
        Assert.Equal("FB_Valve", (string?)block["name"]);
        Assert.Equal(1, (int?)block["startLine"]);
        Assert.Equal(85, (int?)block["endLine"]);
        var networks = block["networks"]!.AsArray();
        Assert.Equal(new[] { 34, 42, 59, 76 }, networks.Select(n => (int)n!["line"]!));
        Assert.Equal(new[] { 6, 15, 15, 7 }, networks.Select(n => (int)n!["statements"]!));
        Assert.Equal(new[] { "Open on rising edge", "Clear buffer through AR1 (JCN loop)", "Legacy data block access", "Count with LOOP" },
            networks.Select(n => (string?)n!["title"]));
        Assert.Equal(new[] { "M001", "LP01", "ERR", "DONE", "NEXT" }, block["labels"]!.AsArray().Select(n => (string?)n!["name"]));
        var jumps = block["jumps"]!.AsArray();
        Assert.Equal(new[] { "JCN", "JCN", "JC", "JU", "LOOP" }, jumps.Select(n => (string?)n!["instruction"]));
        Assert.Equal(new[] { 41, 48, 74, 75, 79 }, jumps.Select(n => (int)n!["targetLine"]!));
        Assert.Equal(new[] { false, true, false, false, true }, jumps.Select(n => (bool)n!["backward"]!));
        Assert.All(jumps, j => Assert.False((bool?)j!["crossNetwork"]));
        Assert.Empty(block["undefinedLabels"]!.AsArray());
        var counts = JsonNode.Parse("""
            {"addressRegister":5,"memoryIndirect":1,"dbRegister":3,"pointerLiteral":2,"accumulator":1,
             "edgeMemory":1,"absoluteAddress":4,"statusWord":0,"mcr":0,"undefinedLabel":0}
            """);
        Assert.True(JsonNode.DeepEquals(counts, block["riskCounts"]));
        Assert.True(JsonNode.DeepEquals(counts, stl["riskCounts"]));
        var lookup = stl["symbolLookup"]!;
        Assert.Equal("applied", (string?)lookup["status"]);
        Assert.Equal(3, (int?)lookup["eligible"]);
        Assert.Equal(2, (int?)lookup["resolved"]);
        Assert.Equal(0, (int?)lookup["ambiguous"]);
        var findings = data["findings"]!.AsArray();
        var sites = findings.Select(f => ((int)f!["line"]!, (int)f["network"]!, (string)f["category"]!,
            string.Concat(((string)f["operand"]!).Where(c => !char.IsWhiteSpace(c)))));
        Assert.Equal(new[] {
            (37, 1, "edgeMemory", "#EdgeMem"), (40, 1, "absoluteAddress", "Q0.0"),
            (44, 2, "addressRegister", "#SaveAR1"), (45, 2, "addressRegister", "P##Buffer"), (45, 2, "pointerLiteral", "P##Buffer"),
            (49, 2, "addressRegister", "W[AR1,P#0.0]"), (50, 2, "addressRegister", "P#2.0"), (50, 2, "pointerLiteral", "P#2.0"),
            (58, 2, "addressRegister", "#SaveAR1"), (61, 3, "dbRegister", "DI5"), (62, 3, "dbRegister", "DIW2"),
            (63, 3, "dbRegister", "DB10"), (64, 3, "absoluteAddress", "DBW4"), (68, 3, "memoryIndirect", "DBW[#Ptr]"),
            (69, 3, "accumulator", ""), (70, 3, "absoluteAddress", "MW20"), (71, 3, "absoluteAddress", "I0.1")
        }, sites);
        Assert.Equal(new[] { "RunOut", "StopPB" }, findings.Where(f => f!["symbol"] != null).Select(f => (string?)f!["symbol"]));
        Assert.Equal(new[] { (40, 1, "Q0.0"), (64, 3, "DBW4"), (70, 3, "MW20"), (71, 3, "I0.1") },
            findings.Where(f => (string?)f!["category"] == "absoluteAddress")
                .Select(f => ((int)f!["line"]!, (int)f["network"]!, string.Concat(((string)f["operand"]!).Where(c => !char.IsWhiteSpace(c))))));
    }
}
