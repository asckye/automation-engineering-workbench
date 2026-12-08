using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using TiaMcpServer.ModelContextProtocol;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class EngineeringGuidelineLibraryTests : IDisposable
{
    private const string Library = "library-unit", Closure = "guide-library-closure", Sios = "109747503";
    private const string LibraryScope = "Library-unit hints read .xml, .scl, .udt and .s7dcl exports in this directory after the guideline on "
        + "library handling (SIOS 109747503): an FB or FC whose call or PLC data type closure needs a block or type that is not exported here is "
        + "reported. System instructions are not members; Software Unit rules are not checked.";
    private readonly string root = Directory.CreateTempSubdirectory("audit-guideline-library-").FullName;
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    public void Dispose() => Directory.Delete(root, true);

    private void Copy(string group)
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Fixtures, group)).Where(f => !f.EndsWith(".md", StringComparison.Ordinal)))
            File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
    }

    private JsonObject Audit(string profile) => EngineeringQualityAudit.Audit(root, "[]", "", 100, guidelineProfile: profile);

    private JsonObject Guideline(string profile = Library) => Audit(profile)["guideline"]!.AsObject();

    [Fact]
    public void Missing_callee_block_gets_the_closure_hint_only()
    {
        Copy("LibraryUnit");
        var guideline = Guideline();
        Assert.Equal(new[] { "profiles", "library", "findings", "totalFindings", "truncated", "rules", "notRun", "scope" },
            guideline.Select(kv => kv.Key));
        Assert.Equal(new[] { Library }, guideline["profiles"]!.AsArray().Select(p => (string?)p));
        Assert.Equal("""{"siosEntryId":"109747503","document":"Guideline on Library Handling in TIA Portal","blocksRead":7}""",
            guideline["library"]!.ToJsonString());
        var rows = guideline["findings"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.All(rows, r => Assert.Equal("FB_Feeder", (string?)r["blockName"]));
        Assert.Equal(new[] { "FC_Missing", "UDT_Recipe" }, rows.Select(r => (string?)r["symbol"]));
        var row = rows[0];
        Assert.Equal(new[] { "file", "blockName", "rule", "domain", "siosEntryId", "severity", "symbol", "message" }, row.Select(kv => kv.Key));
        Assert.Equal(Path.Combine(root, "FB_Feeder.scl"), (string?)row["file"]);
        Assert.Equal(Closure, (string?)row["rule"]);
        Assert.Equal("RU", (string?)row["domain"]);
        Assert.Equal(Sios, (string?)row["siosEntryId"]);
        Assert.Equal("warning", (string?)row["severity"]);
        Assert.Equal("FB FB_Feeder needs the block \"FC_Missing\", which is not exported in this directory. Export it with the block or keep the "
            + "block out of the library.", (string?)row["message"]);
        Assert.Equal("FB FB_Feeder needs the PLC data type, FB type or global constant \"UDT_Recipe\", which is not exported in this directory. "
            + "Export it with the block or keep the block out of the library.", (string?)rows[1]["message"]);
        Assert.Equal(2, (int)guideline["totalFindings"]!);
        var rule = Assert.Single(guideline["rules"]!.AsArray())!;
        Assert.Equal("""{"id":"guide-library-closure","domain":"RU","siosEntryId":"109747503","guidelineRules":[],"blocksChecked":5}""",
            rule.ToJsonString());
        Assert.Empty(guideline["notRun"]!.AsArray());
        Assert.Equal(LibraryScope, (string?)guideline["scope"]);
    }

    [Fact]
    public void Closure_hint_names_the_block_that_needs_a_missing_member()
    {
        Copy("LibraryUnit");
        File.WriteAllText(Path.Combine(root, "FB_Line.scl"), "FUNCTION_BLOCK \"FB_Line\"\nVERSION : 0.1\nVAR\n    instFeeder : \"FB_Feeder\";\n" +
            "END_VAR\nBEGIN\n    #instFeeder(run := TRUE);\nEND_FUNCTION_BLOCK\n");
        var rows = Guideline()["findings"]!.AsArray().OfType<JsonObject>().Where(r => (string?)r["blockName"] == "FB_Line").ToArray();
        Assert.Equal(new[] { "FC_Missing", "UDT_Recipe" }, rows.Select(r => (string?)r["symbol"]));
        Assert.StartsWith("FB FB_Line needs the block \"FC_Missing\" (through FB_Feeder), which is not exported in this directory.",
            (string)rows[0]["message"]!, StringComparison.Ordinal);
    }

    [Theory, InlineData("Guideline"), InlineData("LibraryUnit")]
    public void Library_profile_leaves_the_audit_and_the_plc_core_section_unchanged(string group)
    {
        Copy(group);
        var plain = Audit("");
        var plc = Guideline("plc-core");
        var profiled = Audit("plc-core,library-unit");
        var both = profiled["guideline"]!.AsObject();
        profiled.Remove("guideline");
        Assert.Equal(plain.ToJsonString(), profiled.ToJsonString());
        Assert.Equal(new[] { "plc-core", Library }, both["profiles"]!.AsArray().Select(p => (string?)p));
        Assert.Equal(new[] { "profiles", "source", "library", "findings", "totalFindings", "truncated", "rules", "notRun", "scope" },
            both.Select(kv => kv.Key));
        var findings = both["findings"]!.AsArray().OfType<JsonObject>().ToArray();
        int count = plc["findings"]!.AsArray().Count;
        Assert.Equal(plc["findings"]!.ToJsonString(), new JsonArray(findings.Take(count).Select(f => f.DeepClone()).ToArray()).ToJsonString());
        Assert.All(findings.Skip(count), f => Assert.Equal(Closure, (string?)f["rule"]));
        Assert.Equal(plc["rules"]!.ToJsonString(), new JsonArray(both["rules"]!.AsArray().Take(6).Select(r => r!.DeepClone()).ToArray()).ToJsonString());
        Assert.Equal((string)plc["scope"]! + " " + LibraryScope, (string?)both["scope"]);
    }

    [Fact]
    public void Library_profile_does_not_change_the_default_output()
    {
        Copy("LibraryUnit");
        string plain = Audit("").ToJsonString();
        Guideline();
        Assert.Equal(plain, Audit("").ToJsonString());
        Assert.False(Audit("").ContainsKey("guideline"));
    }

    [Fact]
    public void Extractor_limit_is_reported_in_notRun_and_not_as_an_audit_failure()
    {
        Copy("LibraryUnit");
        for (int i = 0; i < ReusableBlockExtractor.MaxDocuments; i++) File.WriteAllText(Path.Combine(root, "x" + i + ".udt"), "");
        var audit = Audit(Library);
        Assert.Equal(Audit("")["failures"]!.ToJsonString(), audit["failures"]!.ToJsonString());
        var guideline = audit["guideline"]!;
        Assert.Empty(guideline["findings"]!.AsArray());
        var notRun = Assert.Single(guideline["notRun"]!.AsArray())!;
        Assert.Equal(Closure, (string?)notRun["rule"]);
        Assert.Equal("Library closure not checked: Maximum 2000 export documents. (Parameter 'directoryPath')", (string?)notRun["reason"]);
        Assert.Equal(0, (int)guideline["rules"]![0]!["blocksChecked"]!);
    }
}
