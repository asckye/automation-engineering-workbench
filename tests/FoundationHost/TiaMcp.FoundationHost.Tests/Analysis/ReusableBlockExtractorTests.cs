using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcpServer.ModelContextProtocol;
using Xunit;

public sealed class ReusableBlockExtractorTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("library-extract-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "LibraryUnit");
    public void Dispose() => Directory.Delete(root, true);

    private void CopyAll()
    {
        foreach (string file in Directory.GetFiles(Fixtures).Where(f => !f.EndsWith(".md", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
    }

    private JsonObject Candidate(string name)
    {
        CopyAll();
        return Candidate(ReusableBlockExtractor.Analyze(root), name);
    }

    private static JsonObject Candidate(JsonObject result, string name) =>
        Assert.Single(result["candidates"]!.AsArray().OfType<JsonObject>(), c => (string?)c["name"] == name);

    private static string[] Names(JsonNode? array) => array!.AsArray().Select(n => (string)n!).ToArray();

    private int Line(string file, string text) =>
        Array.FindIndex(File.ReadAllLines(Path.Combine(root, file)), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    [Fact]
    public void Pure_cylinder_closure_holds_the_block_and_both_data_types()
    {
        var cylinder = Candidate("FB_Cylinder");
        Assert.Equal(new[] { "name", "kind", "file", "pure", "reasons", "couplings", "closure", "missing", "nearCandidate", "impureMembers",
            "notRead" },
            cylinder.Select(kv => kv.Key));
        Assert.Equal("FB", (string?)cylinder["kind"]);
        Assert.Equal("FB_Cylinder.scl", (string?)cylinder["file"]);
        Assert.True((bool)cylinder["pure"]!);
        Assert.Empty(cylinder["reasons"]!.AsArray());
        Assert.False((bool)cylinder["nearCandidate"]!);
        Assert.Empty(cylinder["couplings"]!.AsArray());
        Assert.Equal(new[] { "FB_Cylinder" }, Names(cylinder["closure"]!["blocks"]));
        Assert.Equal(new[] { "UDT_CylinderCfg", "UDT_CylinderLimits" }, Names(cylinder["closure"]!["types"]));
        // The TON_TIME instance call is a system instruction, not a missing member.
        Assert.Empty(cylinder["missing"]!.AsArray());
        Assert.Empty(cylinder["impureMembers"]!.AsArray());
    }

    [Fact]
    public void Absolute_output_makes_the_function_impure_with_its_location()
    {
        var valve = Candidate("FC_ValveOut");
        Assert.False((bool)valve["pure"]!);
        Assert.False((bool)valve["nearCandidate"]!);
        var coupling = Assert.Single(valve["couplings"]!.AsArray())!.AsObject();
        Assert.Equal("absoluteAddress", (string?)coupling["kind"]);
        Assert.Equal("%Q0.0", (string?)coupling["operand"]);
        Assert.Equal(1, (int?)coupling["network"]);
        Assert.Equal(Line("FC_ValveOut.scl", "%Q0.0 := #open;"), (int?)coupling["line"]);
        Assert.Equal("write", (string?)coupling["access"]);
    }

    [Fact]
    public void Global_data_block_member_makes_the_block_impure()
    {
        var reader = Candidate("FB_LineReader");
        Assert.False((bool)reader["pure"]!);
        var coupling = Assert.Single(reader["couplings"]!.AsArray())!.AsObject();
        Assert.Equal("globalData", (string?)coupling["kind"]);
        Assert.Equal("\"DB_Global\".x", (string?)coupling["operand"]);
        Assert.Equal("DB_Global", (string?)coupling["root"]);
        Assert.Equal(Line("FB_LineReader.scl", "\"DB_Global\".x"), (int?)coupling["line"]);
        Assert.Equal("read", (string?)coupling["access"]);
    }

    [Fact]
    public void Calling_an_impure_function_makes_a_near_candidate()
    {
        var station = Candidate("FB_Station");
        Assert.False((bool)station["pure"]!);
        Assert.True((bool)station["nearCandidate"]!);
        Assert.Empty(station["couplings"]!.AsArray());
        Assert.Equal(new[] { "FB_Station", "FB_Cylinder", "FC_ValveOut" }, Names(station["closure"]!["blocks"]));
        Assert.Equal(new[] { "UDT_CylinderCfg", "UDT_CylinderLimits" }, Names(station["closure"]!["types"]));
        Assert.Empty(station["missing"]!.AsArray());
        Assert.Equal(new[] { "Closure member FC_ValveOut couples to global data or addresses or was not read completely." },
            Names(station["reasons"]));
        var impure = Assert.Single(station["impureMembers"]!.AsArray())!.AsObject();
        Assert.Equal("FC_ValveOut", (string?)impure["name"]);
        Assert.Equal("FC_ValveOut.scl", (string?)impure["file"]);
        Assert.Equal("%Q0.0", (string?)Assert.Single(impure["couplings"]!.AsArray())!["operand"]);
    }

    [Fact]
    public void Callee_and_data_type_outside_the_directory_are_missing()
    {
        var feeder = Candidate("FB_Feeder");
        Assert.False((bool)feeder["pure"]!);
        Assert.False((bool)feeder["nearCandidate"]!);
        // A text call of an unexported name without a member access is not taken for an instance DB.
        Assert.Empty(feeder["couplings"]!.AsArray());
        Assert.Equal(new[] {
            "Closure member \"FC_Missing\" needed by FB_Feeder is missing: Not in supplied exports.",
            "Closure member \"UDT_Recipe\" needed by FB_Feeder is missing: Not in supplied exports.",
        }, Names(feeder["reasons"]));
        var missing = feeder["missing"]!.AsArray().Select(m => m!.AsObject()).ToArray();
        Assert.Equal(new[] { "FC_Missing", "UDT_Recipe" }, missing.Select(m => (string?)m["name"]));
        Assert.Equal(new[] { "block", "type" }, missing.Select(m => (string?)m["kind"]));
        Assert.All(missing, m => Assert.Equal("FB_Feeder", (string?)m["from"]));
        Assert.All(missing, m => Assert.Equal("Not in supplied exports", (string?)m["reason"]));
    }

    [Fact]
    public void Selection_returns_the_closure_files_and_reports_blockers()
    {
        CopyAll();
        var scan = ReusableBlockExtractor.Read(root);
        var cylinder = scan.Select(new[] { "FB_Cylinder" });
        Assert.Equal(new[] { "FB_Cylinder.scl", "UDT_CylinderCfg.xml", "UDT_CylinderLimits.udt" }, cylinder.Files);
        Assert.Empty(cylinder.Impure);
        Assert.Empty(cylinder.Missing);
        Assert.Empty(cylinder.Refused);

        var station = scan.Select(new[] { "FB_Station", "\"FB_Feeder\"", "FB_Station", "UDT_CylinderCfg", "FB_Unknown" });
        Assert.Equal(new[] { "FB_Station", "FB_Feeder" }, station.Blocks.Select(b => b.Name));
        Assert.Equal(new[] { "FB_Cylinder.scl", "FB_Feeder.scl", "FB_Station.scl", "FC_ValveOut.scl", "UDT_CylinderCfg.xml", "UDT_CylinderLimits.udt" },
            station.Files);
        Assert.Equal(new[] { "FC_ValveOut" }, station.Impure.Select(m => m.Name));
        Assert.Equal(new[] { "FC_Missing", "UDT_Recipe" }, station.Missing.Select(m => m.Name));
        Assert.Equal(new[] { ("UDT_CylinderCfg", "Only FB and FC blocks can be selected"), ("FB_Unknown", "Not in supplied exports") },
            station.Refused);
    }

    [Fact]
    public void Know_how_protected_block_is_never_a_candidate()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Guideline", "FB_GuideXml.xml"))
            .Replace("<MemoryLayout>Standard</MemoryLayout>", "<IsKnowHowProtected>true</IsKnowHowProtected><MemoryLayout>Optimized</MemoryLayout>",
                StringComparison.Ordinal);
        Assert.Contains("<IsKnowHowProtected>", source, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "FB_GuideXml.xml"), source);
        var scan = ReusableBlockExtractor.Read(root);
        Assert.Empty(scan.Candidates);
        Assert.Equal(new[] { "FB_GuideXml" }, Names(scan.ToJson()["knowHowProtected"]));
        Assert.Equal(("FB_GuideXml", "Know-how-protected blocks are not candidates"), Assert.Single(scan.Select(new[] { "FB_GuideXml" }).Refused));
    }

    [Fact]
    public void Directory_limits_are_enforced()
    {
        Assert.Throws<AdapterPreconditionException>(() => ReusableBlockExtractor.Analyze("relative"));
        for (int i = 0; i <= ReusableBlockExtractor.MaxDocuments; i++) File.WriteAllText(Path.Combine(root, "x" + i + ".scl"), "");
        Assert.Equal("Maximum 2000 export documents. (Parameter 'directoryPath')",
            Assert.Throws<AdapterPreconditionException>(() => ReusableBlockExtractor.Analyze(root)).Message);
    }

    private JsonObject CouplingCandidate(string file, string name)
    {
        File.Copy(Path.Combine(Fixtures, "Couplings", file), Path.Combine(root, file));
        return Candidate(ReusableBlockExtractor.Analyze(root), name);
    }

    [Fact]
    public void SimaticMl_call_through_a_global_instance_db_is_an_instance_db_coupling()
    {
        var conveyor = CouplingCandidate("FB_Conveyor.xml", "FB_Conveyor");
        Assert.False((bool)conveyor["pure"]!);
        var coupling = Assert.Single(conveyor["couplings"]!.AsArray())!.AsObject();
        Assert.Equal(("instanceDb", "\"FB_Main_DB\"", "FB_Main_DB", 1, "unknown"), ((string?)coupling["kind"], (string?)coupling["operand"],
            (string?)coupling["root"], (int?)coupling["network"], (string?)coupling["access"]));
        Assert.Null(coupling["line"]);
        // The FB type of the instance is the missing member; the rendered call of the DB is not a second one.
        var missing = Assert.Single(conveyor["missing"]!.AsArray())!;
        Assert.Equal(("FB_Main", "block"), ((string?)missing["name"], (string?)missing["kind"]));
    }

    [Fact]
    public void Text_call_of_an_unexported_instance_db_with_a_member_access_is_an_instance_db_coupling()
    {
        var remote = CouplingCandidate("FB_Remote.scl", "FB_Remote");
        Assert.False((bool)remote["pure"]!);
        var couplings = remote["couplings"]!.AsArray().Select(c => c!.AsObject()).ToArray();
        Assert.Equal(new[] { "instanceDb", "instanceDb" }, couplings.Select(c => (string?)c["kind"]));
        Assert.Equal(new[] { "\"IDB_Remote\".done", "\"IDB_Remote\"" }, couplings.Select(c => (string?)c["operand"]));
        Assert.All(couplings, c => Assert.Equal("IDB_Remote", (string?)c["root"]));
        Assert.Equal("IDB_Remote", (string?)Assert.Single(remote["missing"]!.AsArray())!["name"]);
    }

    [Fact]
    public void Whole_global_tag_is_a_global_tag_coupling()
    {
        var motor = CouplingCandidate("FB_Motor.scl", "FB_Motor");
        Assert.False((bool)motor["pure"]!);
        var coupling = Assert.Single(motor["couplings"]!.AsArray())!.AsObject();
        Assert.Equal("globalTag", (string?)coupling["kind"]);
        Assert.Equal("\"Motor_Run\"", (string?)coupling["operand"]);
        Assert.Equal("Motor_Run", (string?)coupling["root"]);
        Assert.Equal(Line("FB_Motor.scl", "\"Motor_Run\" := #run;"), (int?)coupling["line"]);
        Assert.Equal("write", (string?)coupling["access"]);
        Assert.Equal(new[] { "The block couples to global data or addresses; see couplings." }, Names(motor["reasons"]));
    }
}
