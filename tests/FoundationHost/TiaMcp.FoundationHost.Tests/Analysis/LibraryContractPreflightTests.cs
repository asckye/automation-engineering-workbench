using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using TiaMcp.Generation.Tests;
using TiaMcp.Logic.Generation;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

[Collection(BundleSelectionCollection.Name)]
public sealed class LibraryContractPreflightTests : IDisposable
{
    private const string Package = ComponentLibraryFixture.Id;
    private const string Valve = "lib:example.components/FB_Valve2Pos", Rc = "lib:example.components/MCP_RC_FB",
        B2Scl = "lib:example.components/FB_B2_Scl";
    private const string ValveSource = "sources/plc/FB_Valve2Pos.scl";
    private readonly string root = Directory.CreateTempSubdirectory("library-contracts-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static string Repository => TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    private static string RealV21 => Path.Combine(Repository, "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Fixtures/SimaticSd/21-xml");
    private static string GoldenDirectory => Path.Combine(Repository, "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Fixtures/Preflight/golden");
    private static readonly string[] Chain = { "OB_B2_Cyclic.xml", "FB_B2_Fbd_DB.xml", "FB_B2_Fbd.xml", "FB_B2_Scl.xml", "FC_B2_Calc.xml" };
    private string Exports => Directory.CreateDirectory(Path.Combine(root, "exports")).FullName;
    private string DataRoot => Path.Combine(root, "data");
    private StandardPackageStore Store => new(Path.GetDirectoryName(ComponentLibraryFixture.Basic)!, Path.Combine(DataRoot, "standards"));
    public void Dispose() => Directory.Delete(root, true);

    // example.components with the two real V21 blocks FB_B2_Scl and FC_B2_Calc added as source-derived cards.
    private void Library(string id = Package, Action<string>? edit = null)
    {
        string directory = Path.Combine(Store.UserRoot, id, ComponentLibraryFixture.PackageVersion);
        Directory.CreateDirectory(directory);
        foreach (string name in new[] { "FB_B2_Scl.xml", "FC_B2_Calc.xml" }) File.Copy(Path.Combine(RealV21, name), Path.Combine(directory, name));
        ComponentLibraryFixture.Write(directory, (manifest, library) =>
        {
            manifest["id"] = id;
            var releases = manifest["targets"]!["releases"]!;
            var types = library["types"]!.AsArray();
            foreach (var (typeId, kind, file) in new[] { ("fb.b2Scl", "FB", "FB_B2_Scl.xml"), ("fc.b2Calc", "FC", "FC_B2_Calc.xml") })
                types.Add(new JsonObject { ["id"] = typeId, ["kind"] = kind, ["version"] = ComponentLibraryFixture.PackageVersion,
                    ["interface"] = new JsonObject(), ["implementations"] = new JsonArray(new JsonObject {
                        ["kind"] = "plcDocument", ["files"] = new JsonArray(file), ["releases"] = releases.DeepClone() }) });
            var byId = types.OfType<JsonObject>().ToDictionary(t => (string)t["id"]!);
            byId["fb.rc"]["callContract"] = JsonNode.Parse("""{"trigger":{"pin":"Start","kind":"risingEdge"},"requiredObClasses":["ProgramCycle"]}""");
            byId["fb.valve2Pos"]["callContract"] = JsonNode.Parse("""{"mutuallyExclusivePins":[["OpenFeedback","ClosedFeedback"]]}""");
            byId["fb.b2Scl"]["callContract"] = JsonNode.Parse("""{"trigger":{"pin":"Enable","kind":"risingEdge"},"requiredObClasses":["ProgramCycle"]}""");
            edit?.Invoke(directory);
        });
    }

    private LibraryIndex Index()
    {
        if (!Directory.Exists(Store.UserRoot)) Library();
        var index = Store.EnabledIndex();
        Assert.Empty(index.Issues);
        return index;
    }

    private string Copy(string source, string? name = null, Func<string, string>? edit = null)
    {
        string text = File.ReadAllText(source);
        string target = Path.Combine(Exports, name ?? Path.GetFileName(source));
        File.WriteAllText(target, edit == null ? text : edit(text), new UTF8Encoding(false));
        return target;
    }

    private string Real(string name, Func<string, string>? edit = null) => Copy(Path.Combine(RealV21, name), null, edit);
    private string Own(string name, Func<string, string>? edit = null) => Copy(Path.Combine(Fixtures, "LibraryContracts", name), null, edit);

    private static Func<string, string> Replace(string original, string replacement) => text =>
    {
        string lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string from = original.ReplaceLineEndings(lineEnding);
        string to = replacement.ReplaceLineEndings(lineEnding);
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    };

    private JsonObject Audit(LibraryIndex? libraries) =>
        EngineeringQualityAudit.Audit(Exports, "[]", "", 100, false, true, "", "", libraries);

    private static JsonObject? Row(JsonObject report) => report["preflight"]!["checks"]!.AsArray().OfType<JsonObject>()
        .SingleOrDefault(c => (string?)c["id"] == "libraryContracts");
    private static string[] NotRun(JsonObject report) => (Row(report)!["notRun"]?.AsArray() ?? new JsonArray()).Select(n => (string)n!).ToArray();
    private static JsonObject[] Library(JsonObject report, string? rule = null) => report["findings"]!.AsArray().OfType<JsonObject>()
        .Where(f => ((string)f["rule"]!).StartsWith("library-contract-", StringComparison.Ordinal) && (rule == null || (string?)f["rule"] == rule))
        .ToArray();

    private static int Line(string file, string text) => Array.FindIndex(File.ReadAllLines(file), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private static void AssertRow(JsonObject row, string rule, string severity, string block, string symbol, int? network, int? line, string card)
    {
        Assert.Equal(rule, (string?)row["rule"]);
        Assert.Equal(severity, (string?)row["severity"]);
        Assert.Equal(block, (string?)row["blockName"]);
        Assert.Equal(symbol, (string?)row["symbol"]);
        Assert.Equal(network, (int?)row["network"]);
        Assert.Equal(line, (int?)row["line"]);
        Assert.StartsWith("Call to " + card + " (1.0.0)", (string?)row["message"], StringComparison.Ordinal);
        var keys = new[] { "file", "rule", "severity", "message", "blockName", "symbol", "network", "line" };
        Assert.Equal(keys.Where(row.ContainsKey), row.Select(kv => kv.Key));
    }

    [Fact]
    public void Unknown_pin_and_wrong_direction_are_errors()
    {
        Real("FB_B2_Scl.xml", Replace("<Parameter Name=\"A\" UId=\"54\">", "<Parameter Name=\"X\" UId=\"54\">"));
        Own("FB_SclCaller.xml", Replace("<Token Text=\"=&gt;\" UId=\"116\" />", "<Token Text=\":=\" UId=\"116\" />"));
        Real("FB_B2_Fbd.xml", Replace("<Parameter Name=\"Busy\" Section=\"Output\"", "<Parameter Name=\"Busy\" Section=\"Input\""));
        string text = Own("FB_TextCaller.scl");
        var rows = Library(Audit(Index()), "library-contract-pin");
        Assert.Equal(5, rows.Length);
        AssertRow(rows.Single(r => (string?)r["symbol"] == "X"), "library-contract-pin", "error", "FB_B2_Scl", "X", 1, null,
            "lib:example.components/FC_B2_Calc");
        AssertRow(rows.Single(r => (string?)r["symbol"] == "Run"), "library-contract-pin", "error", "FB_SclCaller", "Run", 1, null, Rc);
        AssertRow(rows.Single(r => (string?)r["symbol"] == "Busy"), "library-contract-pin", "error", "FB_B2_Fbd", "Busy", 2, null, B2Scl);
        int line = Line(text, "#Valve(");
        AssertRow(rows.Single(r => (string?)r["symbol"] == "Bogus"), "library-contract-pin", "error", "FB_TextCaller", "Bogus", null, line, Valve);
        var direction = rows.Single(r => (string?)r["symbol"] == "OpenCommand");
        AssertRow(direction, "library-contract-pin", "error", "FB_TextCaller", "OpenCommand", null, line, Valve);
        Assert.Contains("is not on the card", (string?)rows.Single(r => (string?)r["symbol"] == "Bogus")["message"], StringComparison.Ordinal);
        Assert.Contains("the card lists it under out", (string?)direction["message"], StringComparison.Ordinal);
    }

    [Fact]
    public void Graphical_type_mismatch_is_an_error_and_scl_types_are_not_run()
    {
        Real("FB_B2_Fbd.xml", Replace("<Parameter Name=\"Enable\" Section=\"Input\" Type=\"Bool\" />",
            "<Parameter Name=\"Enable\" Section=\"Input\" Type=\"Int\" />"));
        Real("FB_B2_Scl.xml");
        var report = Audit(Index());
        var row = Assert.Single(Library(report));
        AssertRow(row, "library-contract-type", "error", "FB_B2_Fbd", "Enable", 2, null, B2Scl);
        Assert.Contains("has type Int; the card lists Bool", (string?)row["message"], StringComparison.Ordinal);
        Assert.Contains("pin types of SCL and text calls", NotRun(report));
        Assert.DoesNotContain("graphical pins without Section", NotRun(report));

        Real("FB_B2_Fbd.xml", Replace("<Parameter Name=\"Busy\" Section=\"Output\" Type=\"Bool\" />", "<Parameter Name=\"Busy\" Type=\"Bool\" />"));
        report = Audit(Index());
        Assert.Empty(Library(report));
        Assert.Contains("graphical pins without Section", NotRun(report));
    }

    [Fact]
    public void Graphical_return_value_is_compared_with_the_card_return_type_only()
    {
        Func<string, string> call = Replace("""
                  <CallInfo Name="FB_B2_Scl" BlockType="FB">
                    <Instance Scope="LocalVariable" UId="24">
                      <Component Name="SclInst" />
                    </Instance>
                    <Parameter Name="Enable" Section="Input" Type="Bool" />
                    <Parameter Name="Busy" Section="Output" Type="Bool" />
""".Replace("\r\n", "\n"), """
                  <CallInfo Name="FC_B2_Calc" BlockType="FC">
                    <Parameter Name="A" Section="Input" Type="Int" />
                    <Parameter Name="B" Section="Input" Type="Int" />
                    <Parameter Name="RET_VAL" Section="Return" Type="Int" />
""".Replace("\r\n", "\n"));
        Real("FB_B2_Fbd.xml", text => call(text.Replace("\r\n", "\n")));
        Assert.Empty(Library(Audit(Index())));

        Real("FB_B2_Fbd.xml", text => call(text.Replace("\r\n", "\n")).Replace("Name=\"RET_VAL\" Section=\"Return\" Type=\"Int\"",
            "Name=\"RET_VAL\" Section=\"Return\" Type=\"Real\"", StringComparison.Ordinal));
        var row = Assert.Single(Library(Audit(Index())));
        AssertRow(row, "library-contract-type", "error", "FB_B2_Fbd", "RET_VAL", 2, null, "lib:example.components/FC_B2_Calc");
    }

    [Fact]
    public void Edge_triggered_pin_at_constant_true_is_an_error()
    {
        Own("FB_SclCaller.xml");
        var rows = Library(Audit(Index()), "library-contract-trigger");
        Assert.Single(rows);
        AssertRow(rows[0], "library-contract-trigger", "error", "FB_SclCaller", "Start", 1, null, Rc);
        Assert.Contains("rising edge", (string?)rows[0]["message"], StringComparison.Ordinal);

        Real("FB_B2_Fbd.xml", text => text.Replace("\r\n", "\n").Replace("""
                <Access Scope="GlobalVariable" UId="21">
                  <Symbol>
                    <Component Name="DB_B2_Std" />
                    <Component Name="Ready" />
                  </Symbol>
                </Access>
                <Access Scope="GlobalVariable" UId="22">
""".Replace("\r\n", "\n"), """
                <Access Scope="LiteralConstant" UId="21">
                  <Constant>
                    <ConstantType>Bool</ConstantType>
                    <ConstantValue>TRUE</ConstantValue>
                  </Constant>
                </Access>
                <Access Scope="GlobalVariable" UId="22">
""".Replace("\r\n", "\n"), StringComparison.Ordinal));
        rows = Library(Audit(Index()), "library-contract-trigger");
        Assert.Equal(2, rows.Length);
        AssertRow(rows.Single(r => (string?)r["blockName"] == "FB_B2_Fbd"), "library-contract-trigger", "error", "FB_B2_Fbd", "Enable", 2, null, B2Scl);
    }

    [Fact]
    public void Scl_expression_starting_with_true_is_not_constant_true()
    {
        // Start := TRUE AND #a, in the Blank/Token/Access shapes of the real V21 export in SymbolQuotingReadbackTests.
        const string end = "</Parameter>\n      <Token Text=\",\" UId=\"112\" />";
        Own("FB_SclCaller.xml", Replace(end, "<Blank UId=\"300\" /><Token Text=\"AND\" UId=\"301\" /><Blank UId=\"302\" />"
            + "<Access Scope=\"LocalVariable\" UId=\"303\"><Symbol UId=\"304\"><Component Name=\"a\" UId=\"305\" /></Symbol></Access>\n      " + end));
        Assert.Empty(Library(Audit(Index()), "library-contract-trigger"));
    }

    [Fact]
    public void Negated_graphical_pin_is_not_constant_true()
    {
        // LADFBD Call: CallInfo, then the Negated elements of PartSequence_G.
        Own("FB_FbdCaller.xml", Replace("</CallInfo>\n                </Call>",
            "</CallInfo>\n                  <Negated Name=\"OpenFeedback\" />\n                </Call>"));
        Assert.Empty(Library(Audit(Index()), "library-contract-exclusive"));
    }

    [Fact]
    public void Malformed_card_fails_the_check_instead_of_the_audit()
    {
        Own("FB_SclCaller.xml");
        var index = Index();
        index.Cards.Single(c => c.Name == "MCP_RC_FB").Json["callContract"]!["trigger"]!["kind"] = new JsonObject();
        var report = Audit(index);
        Assert.Equal("failed", (string?)Row(report)!["status"]);
        Assert.False((bool)report["preflight"]!["passed"]!);
        var failure = Assert.Single(report["failures"]!.AsArray().OfType<JsonObject>());
        Assert.Equal(Exports, (string?)failure["file"]);
        Assert.False(string.IsNullOrEmpty((string?)failure["error"]));
    }

    [Fact]
    public void Mutually_exclusive_pins_both_true_is_an_error()
    {
        Own("FB_FbdCaller.xml");
        string text = Own("FB_TextCaller.scl");
        var rows = Library(Audit(Index()), "library-contract-exclusive");
        Assert.Equal(2, rows.Length);
        AssertRow(rows[0], "library-contract-exclusive", "error", "FB_FbdCaller", "OpenFeedback,ClosedFeedback", 2, null, Valve);
        AssertRow(rows[1], "library-contract-exclusive", "error", "FB_TextCaller", "OpenFeedback,ClosedFeedback", null, Line(text, "#Valve("), Valve);
        Assert.Contains("mutually exclusive", (string?)rows[0]["message"], StringComparison.Ordinal);
    }

    [Fact]
    public void Call_from_a_cyclic_interrupt_violates_required_program_cycle()
    {
        foreach (string name in Chain) Real(name);
        var report = Audit(Index());
        Assert.Empty(Library(report, "library-contract-ob"));

        Real("OB_B2_Cyclic.xml", Replace("<SecondaryType>ProgramCycle</SecondaryType>", "<SecondaryType>CyclicInterrupt</SecondaryType>"));
        report = Audit(Index());
        var row = Assert.Single(Library(report, "library-contract-ob"));
        AssertRow(row, "library-contract-ob", "warning", "FB_B2_Fbd", B2Scl, 2, null, B2Scl);
        Assert.Contains("OB_B2_Cyclic (CyclicInterrupt)", (string?)row["message"], StringComparison.Ordinal);
        Assert.Contains("requires ProgramCycle", (string?)row["message"], StringComparison.Ordinal);
    }

    [Fact]
    public void Text_instance_db_call_is_resolved_and_unknown_instances_are_counted_not_run()
    {
        string text = Own("FB_TextCaller.scl", Replace("\"DB_TextValve\"(Permit := #p);",
            "\"DB_TextValve\"(Permit := #p, Missing := #p);\n    \"DB_Absent\"(Permit := #p);\n    \"FC_Absent\"(IN := #p);"));
        Own("DB_TextValve.s7dcl");
        Own("DB_SclValve.scl");
        var report = Audit(Index());
        var resolved = Library(report, "library-contract-pin").Single(r => (string?)r["symbol"] == "Missing");
        AssertRow(resolved, "library-contract-pin", "error", "FB_TextCaller", "Missing", null, Line(text, "\"DB_TextValve\"("), Valve);
        Assert.DoesNotContain(Library(report), r => (int?)r["line"] == Line(text, "\"DB_SclValve\"("));
        // DB_SclValve (in the directory, type unread) and DB_Absent (DB-shaped) are instance misses; FC_Absent is just outside the directory.
        Assert.Contains("2 calls with an unresolved instance", NotRun(report));
        Assert.Contains("1 text calls to blocks not in the directory", NotRun(report));
    }

    [Fact]
    public void Correct_calls_pass_the_library_check()
    {
        foreach (string name in Chain) Real(name);
        var without = Audit(null);
        var report = Audit(Index());
        var row = Row(report)!;
        Assert.Equal("passed", (string?)row["status"]);
        Assert.Equal(0, (int?)row["findings"]);
        Assert.Equal(new[] { "pin types of SCL and text calls", "values other than constant TRUE" }, NotRun(report));
        Assert.Empty(Library(report));
        Assert.Equal((bool)without["preflight"]!["passed"]!, (bool)report["preflight"]!["passed"]!);
        Assert.Null(Row(without));
    }

    [Fact]
    public void Library_findings_fail_the_preflight_and_count_in_findings()
    {
        Real("FC_B2_Calc.xml");
        Own("FB_SclCaller.xml");
        var without = Audit(null);
        Assert.True((bool)without["preflight"]!["passed"]!);
        var report = Audit(Index());
        Assert.False((bool)report["preflight"]!["passed"]!);
        Assert.Equal("failed", (string?)Row(report)!["status"]);
        int added = Library(report).Length;
        Assert.Equal(1, added);
        Assert.Equal((int)without["totalFindings"]! + added, (int)report["totalFindings"]!);
        Assert.Equal(added, (int?)Row(report)!["findings"]);
    }

    [Theory, InlineData("Preflight", "preflight"), InlineData("SimaticMl/21", "simaticml-21")]
    public void Without_libraries_the_output_is_byte_identical(string group, string goldenName)
    {
        string directory = Path.GetFullPath(Path.Combine(Fixtures, group));
        string pathPrefix = JsonSerializer.Serialize(directory + Path.DirectorySeparatorChar)[1..^1];
        string Normalized(JsonObject report) => report.ToJsonString().Replace(pathPrefix, "$FIXTURE/", StringComparison.Ordinal);
        string golden = Path.Combine(GoldenDirectory, goldenName + "-preflight.json");
        var report = EngineeringQualityAudit.Audit(directory, "[]", "", 100, preflight: true);
        if (Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1")
        {
            string indented = JsonNode.Parse(Normalized(report))!.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(golden, indented.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n", new UTF8Encoding(false));
            Assert.Fail($"Captured {golden}. Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
        }
        string expected = JsonNode.Parse(File.ReadAllText(golden))!.ToJsonString();
        Assert.Equal(expected, Normalized(report));
        Assert.Equal(expected, Normalized(EngineeringQualityAudit.Audit(directory, "[]", "", 100, false, true, "", "", null)));

        Func<StandardPackageStore> refuse = () => throw new InvalidOperationException("The store must not be read.");
        Assert.Null(PlcLibraryContractAnalyzer.LoadEnabled(null, refuse));
        Assert.Null(PlcLibraryContractAnalyzer.LoadEnabled(DataRoot, refuse));
        Directory.CreateDirectory(Path.Combine(DataRoot, "standards"));
        Assert.Null(PlcLibraryContractAnalyzer.LoadEnabled(DataRoot, refuse));
    }

    [Fact]
    public void Enabled_library_is_loaded_from_the_data_root()
    {
        Library();
        Assert.Equal(Path.Combine(DataRoot, "standards"), Store.UserRoot);
        var index = PlcLibraryContractAnalyzer.LoadEnabled(DataRoot, () => Store);
        Assert.NotNull(index);
        Assert.Contains(index!.Cards, c => c.Reference == Valve);
    }

    [Fact]
    public void Disabled_library_is_not_checked()
    {
        Library();
        var preview = Store.Manage("disable", Package, ComponentLibraryFixture.PackageVersion, "", "", "", "", true, "");
        Store.Manage("disable", Package, ComponentLibraryFixture.PackageVersion, "", "", "", "", false, (string)preview["planHash"]!);
        Own("FB_SclCaller.xml");
        Assert.Null(PlcLibraryContractAnalyzer.LoadEnabled(DataRoot, () => Store));
        Assert.Null(Row(Audit(PlcLibraryContractAnalyzer.LoadEnabled(DataRoot, () => Store))));
    }

    [Fact]
    public void Library_whose_indexing_fails_is_named_in_not_run()
    {
        Library();
        Library("example.broken", directory => File.WriteAllText(Path.Combine(directory, ValveSource), "not an SCL declaration\n"));
        Own("FB_FbdCaller.xml");
        var index = Store.EnabledIndex();
        Assert.Single(index.Issues);
        var report = Audit(index);
        Assert.Equal("library example.broken@1.0.0: index failed", NotRun(report)[0]);
        Assert.Single(Library(report, "library-contract-exclusive"));
    }

    [Fact]
    public void Unreadable_store_lists_the_reason_not_run()
    {
        Library();
        Own("FB_FbdCaller.xml");
        var index = PlcLibraryContractAnalyzer.LoadEnabled(DataRoot, () => throw new IOException("x"));
        var report = Audit(index);
        Assert.Equal(new[] { "component libraries could not be read: x" }, NotRun(report));
        Assert.Equal("passed", (string?)Row(report)!["status"]);
        Assert.Empty(Library(report));
    }

    [Fact]
    public void Ambiguous_card_name_is_not_checked()
    {
        Library();
        Library("example.other");
        Own("FB_FbdCaller.xml");
        var report = Audit(Store.EnabledIndex());
        Assert.Empty(Library(report));
        Assert.Contains("ambiguous library block FB_Valve2Pos: example.components, example.other", NotRun(report));
    }

    [Fact]
    public void Without_preflight_libraries_are_never_loaded()
    {
        Own("FB_SclCaller.xml");
        var plain = EngineeringQualityAudit.Audit(Exports, "[]", "", 100);
        var requested = EngineeringQualityAudit.Audit(Exports, "[]", "", 100, preflight: false, componentLibraries: true);
        Assert.Equal(plain.ToJsonString(), requested.ToJsonString());
        Assert.False(requested.ContainsKey("preflight"));
    }
}
