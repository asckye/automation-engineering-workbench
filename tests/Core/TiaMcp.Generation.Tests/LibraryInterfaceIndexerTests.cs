using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using TiaMcp.Logic.Generation;
using Xunit;
using static TiaMcp.Generation.Tests.ComponentLibraryFixture;

namespace TiaMcp.Generation.Tests;

public sealed class LibraryInterfaceIndexerTests : IDisposable
{
    private const string ValveSource = "sources/plc/FB_Valve2Pos.scl";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "library-index", Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(root, "source");
    private string UserRoot => Path.Combine(root, "user");
    private StandardPackageStore Store => new(Path.GetDirectoryName(Basic)!, UserRoot);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static JsonObject Type(JsonObject library, string id) => library["types"]!.AsArray().Single(t => (string?)t!["id"] == id)!.AsObject();
    private static int Position(JsonObject library, string id) => library["types"]!.AsArray().Select(t => (string?)t!["id"]).ToList().IndexOf(id);
    private static void Replace(string directory, string file, string from, string to)
    {
        string path = Path.Combine(directory, file);
        string text = File.ReadAllText(path);
        Assert.Contains(from, text);
        File.WriteAllText(path, text.Replace(from, to));
    }
    private LibraryIndexResult Index(Action<JsonObject, JsonObject>? edit = null)
    {
        Write(Source, edit);
        return LibraryInterfaceIndexer.Index(StandardPackageLoader.LoadDirectory(Source));
    }
    private static JsonObject Card(LibraryIndexResult result, string typeId)
    {
        Assert.Empty(result.Errors);
        return Assert.Single(result.Cards, c => c.TypeId == typeId).Json;
    }
    private static string[] Names(JsonNode? pins) => pins!.AsArray().Select(p => (string)p!["name"]!).ToArray();
    private static string[] Strings(JsonNode? values) => values!.AsArray().Select(v => (string)v!).ToArray();
    private JsonObject Execute(string action, string version = PackageVersion)
    {
        var preview = Store.Manage(action, Id, version, "", "", "", "", true, "");
        return Store.Manage(action, Id, version, "", "", "", "", false, (string)preview["planHash"]!);
    }

    [Fact]
    public void Scl_card_has_declared_pins_source_defaults_and_udt_closure()
    {
        var card = Card(Index((_, l) => {
            // The copied SCL gets a start value; the declared CycleMs pin gets a comment.
            Replace(Source, ValveSource, "CycleMs : DInt;", "CycleMs : DInt := 10;");
            Type(l, "fb.valve2Pos")["interface"]!["in"]![3]!["comment"] = new JsonObject { ["en-US"] = "Cycle time" };
        }), "fb.valve2Pos");
        Assert.Equal(new[] { "ref", "package", "version", "typeId", "name", "kind", "language", "implementations", "interface", "interfaceSource",
            "requires" }, card.Select(p => p.Key));
        Assert.Equal("lib:example.components/FB_Valve2Pos", (string?)card["ref"]);
        Assert.Equal("declared", (string?)card["interfaceSource"]);
        Assert.Equal(new[] { "Permit", "OpenFeedback", "ClosedFeedback", "CycleMs", "TravelTimeoutMs" }, Names(card["interface"]!["in"]));
        Assert.Equal(new[] { "OpenCommand", "CloseCommand" }, Names(card["interface"]!["out"]));
        var cycle = card["interface"]!["in"]![3]!;
        Assert.Equal("DInt", (string?)cycle["type"]);
        Assert.Equal("10", (string?)cycle["default"]);
        Assert.Equal("Cycle time", (string?)cycle["comment"]!["en-US"]);
        Assert.Null(card["interface"]!["in"]![0]!["default"]);
        Assert.Equal("Hmi", (string?)Assert.Single(card["interface"]!["static"]!.AsArray())!["name"]);
        Assert.Equal(new[] { "UDT_BasicStatus", "UDT_Valve2PosHmi", "UDT_Valve2PosStatus" }, Strings(card["requires"]));
        Assert.Equal(new[] { ValveSource }, Strings(card["implementations"]![0]!["files"]));
    }

    [Fact]
    public void Source_derived_card_when_interface_is_empty()
    {
        var card = Card(Index((_, l) => Type(l, "fb.valve2Pos")["interface"] = new JsonObject()), "fb.valve2Pos");
        Assert.Equal("source", (string?)card["interfaceSource"]);
        Assert.Equal(new[] { "in", "out" }, card["interface"]!.AsObject().Select(p => p.Key));
        Assert.Equal("DInt", (string?)card["interface"]!["in"]![3]!["type"]);
        Assert.DoesNotContain("comment", card.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(card["warnings"]);
        Assert.Equal(new[] { "UDT_BasicStatus", "UDT_Valve2PosHmi", "UDT_Valve2PosStatus" }, Strings(card["requires"]));
    }

    [Fact]
    public void SimaticMl_card_reads_start_value_and_lists_external_call_as_unresolved()
    {
        // The copied export gets the element form of a start value on Start.
        var card = Card(Index((_, _) => Replace(Source, Xml, "<Member Name=\"Start\" Datatype=\"Bool\" />",
            "<Member Name=\"Start\" Datatype=\"Bool\"><StartValue>true</StartValue></Member>")), "fb.rc");
        Assert.Equal("declared", (string?)card["interfaceSource"]);
        Assert.Equal("MCP_RC_FB", (string?)card["name"]);
        Assert.Equal("true", (string?)card["interface"]!["in"]![0]!["default"]);
        Assert.Equal(new[] { "MCP_RC_FC" }, Strings(card["unresolved"]));
        Assert.Null(card["requires"]);
    }

    [Fact]
    public void S7dcl_card_and_call_closure()
    {
        var result = Index((m, l) => {
            // Two V21 SIMATIC SD exports with their resource files become plcDocument types.
            foreach (var name in new[] { "FB_B2_Scl.s7dcl", "FB_B2_Scl.s7res", "FC_B2_Calc.s7dcl", "FC_B2_Calc.s7res" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticSd", "21", name), Path.Combine(Source, name));
            foreach (var (id, kind, file) in new[] { ("fb.b2", "FB", "FB_B2_Scl.s7dcl"), ("fc.b2", "FC", "FC_B2_Calc.s7dcl") })
                l["types"]!.AsArray().Add(new JsonObject { ["id"] = id, ["kind"] = kind, ["version"] = PackageVersion, ["interface"] = new JsonObject(),
                    ["implementations"] = new JsonArray(new JsonObject { ["releases"] = m["targets"]!["releases"]!.DeepClone(),
                        ["kind"] = "plcDocument", ["files"] = new JsonArray(file) }) });
        });
        var block = Card(result, "fb.b2");
        Assert.Equal("FB_B2_Scl", (string?)block["name"]);
        Assert.Equal(new[] { "Enable" }, Names(block["interface"]!["in"]));
        Assert.Equal(new[] { "Busy" }, Names(block["interface"]!["out"]));
        Assert.Equal(new[] { "FC_B2_Calc" }, Strings(block["requires"]));
        var function = Card(result, "fc.b2");
        Assert.Equal("Int", (string?)function["interface"]!["return"]);
        Assert.Equal(new[] { "A", "B" }, Names(function["interface"]!["in"]));
    }

    [Fact]
    public void Declared_return_type_that_differs_from_the_source_warns_without_declared_pins()
    {
        var function = Card(Index((m, l) => {
            // The V21 SIMATIC SD FC returns Int; the type declares Real and no pins.
            foreach (var name in new[] { "FC_B2_Calc.s7dcl", "FC_B2_Calc.s7res" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticSd", "21", name), Path.Combine(Source, name));
            l["types"]!.AsArray().Add(new JsonObject { ["id"] = "fc.b2", ["kind"] = "FC", ["version"] = PackageVersion, ["interface"] = new JsonObject(),
                ["returnType"] = "Real", ["implementations"] = new JsonArray(new JsonObject { ["releases"] = m["targets"]!["releases"]!.DeepClone(),
                    ["kind"] = "plcDocument", ["files"] = new JsonArray("FC_B2_Calc.s7dcl") }) });
        }), "fc.b2");
        Assert.Equal("source", (string?)function["interfaceSource"]);
        Assert.Equal("Int", (string?)function["interface"]!["return"]);
        Assert.Contains("return", (string?)Assert.Single(function["warnings"]!.AsArray()));
    }

    [Fact]
    public void Pre_release_identifiers_follow_semver_precedence()
    {
        var ordered = new[] { "1.0.0-1", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-beta.2", "1.0.0-beta.9", "1.0.0-beta.10", "1.0.0-beta.10.1", "1.0.0" };
        Assert.Equal(ordered, ordered.Reverse().OrderBy(v => v, StandardPackageStore.SemVerComparer));
        Assert.True(StandardPackageStore.SemVerComparer.Compare("1.0.0-beta.10", "1.0.0-beta.9") > 0);
    }

    [Fact]
    public void Declared_and_source_interface_mismatch_gives_a_source_card_with_a_warning()
    {
        var card = Card(Index((_, l) => Type(l, "fb.valve2Pos")["interface"]!["in"]![3]!["type"] = "Int"), "fb.valve2Pos");
        Assert.Equal("source", (string?)card["interfaceSource"]);
        Assert.Equal("DInt", (string?)card["interface"]!["in"]![3]!["type"]);
        Assert.Contains("CycleMs", (string?)Assert.Single(card["warnings"]!.AsArray()));
        Assert.Equal("warnings", card.Last().Key);
    }

    [Fact]
    public void Duplicate_derived_name_in_one_package_is_an_index_error()
    {
        int position = -1;
        var result = Index((_, l) => {
            var copy = Type(l, "fc.external").DeepClone().AsObject();
            copy["id"] = "fc.externalCopy";
            l["types"]!.AsArray().Add(copy);
            position = l["types"]!.AsArray().Count - 1;
        });
        Assert.Empty(result.Cards);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("/parts/library/types/" + position, "index"), (error.Path, error.Rule));
        Assert.Contains("FC_External", error.Message);
    }

    [Fact]
    public void Source_that_does_not_parse_is_an_index_error()
    {
        int position = -1;
        var result = Index((_, l) => {
            File.WriteAllText(Path.Combine(Source, ValveSource), "not an SCL declaration\n");
            position = Position(l, "fb.valve2Pos");
        });
        Assert.Empty(result.Cards);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("/parts/library/types/" + position, "index"), (error.Path, error.Rule));
        Assert.Contains("fb.valve2Pos", error.Message);
        Assert.Contains("no named declaration", error.Message);
    }

    [Fact]
    public void Global_library_card_without_interface_has_source_none_and_no_files()
    {
        var card = Card(Index(), "fc.external");
        Assert.Equal("none", (string?)card["interfaceSource"]);
        Assert.Equal("{}", card["interface"]!.ToJsonString());
        Assert.Equal("FC_External", (string?)card["name"]);
        Assert.Null(card["language"]);
        var implementation = card["implementations"]![0]!.AsObject();
        Assert.Equal(new[] { "kind", "releases", "library", "typePath", "versionRange" }, implementation.Select(p => p.Key));
        Assert.Equal("example.external", (string?)implementation["library"]);
    }

    [Fact]
    public void Call_contract_round_trips_and_unknown_contract_pin_is_an_error()
    {
        var contract = JsonNode.Parse("""
            {"trigger":{"pin":"Start","kind":"risingEdge"},"requiredObClasses":["ProgramCycle"],"recommendedDefaults":{"Start":"FALSE"}}
            """)!;
        var card = Card(Index((_, l) => Type(l, "fb.rc")["callContract"] = contract.DeepClone()), "fb.rc");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Encoding.UTF8.GetString(CanonicalJson.Encode(CanonicalJson.Parse(contract.ToJsonString()))))!,
            card["callContract"]));
        Assert.Equal("callContract", card.Last().Key);

        // Declared interface: the output pin Run cannot trigger the block; refused when the package loads.
        Write(Path.Combine(root, "declared"), (_, l) => Type(l, "fb.rc")["callContract"] = JsonNode.Parse("""{"trigger":{"pin":"Run","kind":"level"}}"""));
        var load = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Path.Combine(root, "declared")));
        Assert.Contains(load.Errors, e => e.Rule == "reference" && e.Path.EndsWith("/callContract/trigger/pin", StringComparison.Ordinal));

        // Source-derived interface: the unknown pin is reported by the indexer, and the document stays valid.
        Write(Path.Combine(root, "derived"), (_, l) => {
            Type(l, "fb.valve2Pos")["interface"] = new JsonObject();
            Type(l, "fb.valve2Pos")["callContract"] = JsonNode.Parse("""{"recommendedDefaults":{"Missing":"1"}}""");
        });
        var validation = Store.Validate("", "", Path.Combine(root, "derived"));
        Assert.True((bool?)validation["valid"]);
        var row = Assert.Single(validation["indexErrors"]!.AsArray())!;
        Assert.Equal("index", (string?)row["rule"]);
        Assert.Contains("Missing", (string?)row["message"]);
    }

    [Fact]
    public void Call_contract_on_a_standard_package_and_returnType_on_an_FB_are_validation_errors()
    {
        Write(Source, (m, l) => {
            m["kind"] = "standardPackage";
            l["types"]!.AsArray().Remove(Type(l, "fb.rc"));
            Type(l, "fb.valve2Pos")["callContract"] = JsonNode.Parse("""{"requiredObClasses":["ProgramCycle"]}""");
        });
        var standard = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Source));
        Assert.Contains(standard.Errors, e => e.Rule == "kind" && e.Path.EndsWith("/callContract", StringComparison.Ordinal));

        Write(Path.Combine(root, "fb"), (_, l) => Type(l, "fb.valve2Pos")["returnType"] = "Int");
        var function = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Path.Combine(root, "fb")));
        Assert.Contains(function.Errors, e => e.Rule == "kind" && e.Path.EndsWith("/returnType", StringComparison.Ordinal));
    }

    [Fact]
    public void Requires_unknown_type_id_is_a_validation_error()
    {
        Write(Source, (_, l) => Type(l, "fc.external")["requires"] = new JsonArray("udt.missing"));
        var error = Assert.Throws<GenerationValidationException>(() => StandardPackageLoader.LoadDirectory(Source));
        Assert.Contains(error.Errors, e => e.Rule == "reference" && e.Path.EndsWith("/requires", StringComparison.Ordinal));

        var card = Card(Index((_, l) => Type(l, "fc.external")["requires"] = new JsonArray("udt.basicStatus")), "fc.external");
        Assert.Equal(new[] { "UDT_BasicStatus" }, Strings(card["requires"]));
    }

    [Fact]
    public void Search_ranks_exact_name_first_matches_chinese_title_and_skips_disabled_and_standard_packages()
    {
        void Edit(JsonObject _, JsonObject l)
        {
            // A global-library FC named exactly Valve2Pos, and a Chinese title on the SimaticML block.
            var exact = Type(l, "fc.external").DeepClone().AsObject();
            exact["id"] = "fc.valve";
            exact["implementations"]![0]!["typePath"] = "Types/Valve2Pos";
            l["types"]!.AsArray().Add(exact);
            Type(l, "fb.rc")["title"] = new JsonObject { ["en-US"] = "Valve helper", ["zh-CN"] = "电机运行" };
        }
        Write(Path.Combine(UserRoot, Id, PackageVersion), Edit);
        string[] Found(string query, out JsonObject result)
        {
            result = Store.Search(query);
            Assert.All(result["matches"]!.AsArray(), m => Assert.Equal(Id, (string?)m!["package"]));
            return result["matches"]!.AsArray().Select(m => (string)m!["name"]!).ToArray();
        }
        Assert.Equal(new[] { "Valve2Pos", "FB_Valve2Pos", "UDT_Valve2PosHmi", "UDT_Valve2PosStatus" }, Found(" valve2pos ", out var exact));
        Assert.Equal("valve2pos", (string?)exact["query"]);
        Assert.Equal(new[] { "FB_Valve2Pos", "UDT_Valve2PosHmi", "UDT_Valve2PosStatus", "Valve2Pos", "MCP_RC_FB" }, Found("valve", out var all));
        Assert.Equal(5, (int?)all["total"]);
        Assert.False((bool?)all["truncated"]);
        Assert.Empty(all["issues"]!.AsArray());
        Assert.Equal(new[] { "MCP_RC_FB" }, Found("运行", out _));
        Assert.Equal(new[] { "UDT_Valve2PosHmi" }, Found("valve cmdreset", out _));

        Write(Path.Combine(UserRoot, Id, "1.1.0"), (m, l) => { Edit(m, l); m["version"] = "1.1.0"; });
        Found("FB_Valve2Pos", out var versions);
        Assert.Equal(new[] { "1.1.0", "1.0.0" }, versions["matches"]!.AsArray().Select(m => (string)m!["version"]!));
        Assert.Equal("1.1.0", Store.EnabledIndex().Find("lib:example.components/FB_Valve2Pos")!.Version);
        Assert.Null(Store.EnabledIndex().Find("lib:example.components/Missing"));

        Execute("disable");
        Execute("disable", "1.1.0");
        Assert.Empty(Found("valve", out var none));
        Assert.Equal(0, (int?)none["total"]);
    }

    [Fact]
    public void Search_reports_a_broken_package_in_issues_without_throwing()
    {
        Write(Path.Combine(UserRoot, Id, PackageVersion),
            (_, _) => File.WriteAllText(Path.Combine(UserRoot, Id, PackageVersion, ValveSource), "not an SCL declaration\n"));
        var result = Store.Search("valve");
        Assert.Empty(result["matches"]!.AsArray());
        var issue = Assert.Single(result["issues"]!.AsArray())!;
        Assert.Equal(Id, (string?)issue["package"]);
        Assert.Equal("index", (string?)issue["errors"]![0]!["rule"]);
    }

    [Fact]
    public void Search_refuses_blank_and_overlong_query()
    {
        foreach (var query in new[] { "   ", new string('a', 201) })
            Assert.Equal("query", Assert.Throws<ArgumentException>(() => Store.Search(query)).ParamName);
        Assert.Equal(0, (int?)Store.Search(new string('a', 200))["total"]);
    }

    [Fact]
    public void Validate_reports_cards_and_index_errors_and_import_keeps_an_unindexable_component_library()
    {
        Write(Source);
        var good = Store.Validate("", "", Source);
        Assert.Equal(6, (int?)good["cards"]);
        Assert.Empty(good["indexErrors"]!.AsArray());
        Assert.Null(Store.Manage("import", "", "", Source, "", "", "", true, "")["indexErrors"]);
        var standard = Store.Validate("tiamcp.basic", "1.0.0");
        Assert.False(standard.ContainsKey("cards"));
        Assert.False(standard.ContainsKey("indexErrors"));

        string broken = Path.Combine(root, "broken");
        Write(broken, (_, _) => File.WriteAllText(Path.Combine(broken, ValveSource), "not an SCL declaration\n"));
        var validation = Store.Validate("", "", broken);
        Assert.True((bool?)validation["valid"]);
        Assert.Equal("index", (string?)Assert.Single(validation["indexErrors"]!.AsArray())!["rule"]);
        var preview = Store.Manage("import", "", "", broken, "", "", "", true, "");
        Assert.Single(preview["indexErrors"]!.AsArray());
        var executed = Store.Manage("import", "", "", broken, "", "", "", false, (string)preview["planHash"]!);
        Assert.True((bool?)executed["executed"]);
        Assert.Single(executed["indexErrors"]!.AsArray());
        Assert.Single(Store.Search("valve")["issues"]!.AsArray());
    }

    [Fact]
    public void Summary_is_null_for_missing_root_empty_store_disabled_only_and_bad_state_file()
    {
        Assert.Null(StandardPackageStore.LibrarySummary(Path.Combine(root, "missing")));
        Directory.CreateDirectory(UserRoot);
        Assert.Null(StandardPackageStore.LibrarySummary(UserRoot));
        Install(UserRoot);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", StandardPackageStore.LibrarySummary(UserRoot)!.ToJsonString());
        Execute("disable");
        Assert.Null(StandardPackageStore.LibrarySummary(UserRoot));

        string other = Path.Combine(root, "bad-state");
        Install(other);
        File.WriteAllText(Path.Combine(other, "library-state.json"), "{");
        var skipped = new List<string>();
        Assert.Null(StandardPackageStore.LibrarySummary(other, skipped));
        Assert.Single(skipped);
    }

    [Fact]
    public void Summary_is_at_most_200_bytes_with_40_libraries_and_sets_more()
    {
        for (int i = 0; i < 40; i++)
        {
            string id = "lib.n" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            Write(Path.Combine(UserRoot, id, PackageVersion), (m, _) => m["id"] = id);
        }
        var summary = StandardPackageStore.LibrarySummary(UserRoot)!;
        Assert.True(Encoding.UTF8.GetByteCount(summary.ToJsonString()) <= 200, summary.ToJsonString());
        var enabled = Strings(summary["enabled"]);
        Assert.NotEmpty(enabled);
        Assert.Equal(enabled.OrderBy(e => e, StringComparer.Ordinal), enabled);
        Assert.Equal("lib.n00@1.0.0:6", enabled[0]);
        Assert.Equal(40 - enabled.Length, (int?)summary["more"]);
    }

    [Fact]
    public void Summary_skips_a_malformed_manifest_and_reports_it()
    {
        Install(UserRoot);
        string broken = Path.Combine(UserRoot, "broken", PackageVersion);
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "package.json"), "{not json");
        // Library part paths that are not portable package paths, and a null part, are skipped too.
        string?[] parts = { "library\\types.json", "../library.json", "C:/library.json", "/library.json", null };
        for (int i = 0; i < parts.Length; i++)
        {
            string id = "lib.bad" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string directory = Path.Combine(UserRoot, id, PackageVersion);
            Write(directory, (m, _) => m["id"] = id);
            string manifest = Path.Combine(directory, "package.json");
            var json = JsonNode.Parse(File.ReadAllText(manifest))!;
            json["parts"]!["library"] = parts[i];
            File.WriteAllText(manifest, json.ToJsonString());
        }
        var skipped = new List<string>();
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", StandardPackageStore.LibrarySummary(UserRoot, skipped)!.ToJsonString());
        Assert.Equal(1 + parts.Length, skipped.Count);
        Assert.Contains(skipped, s => s.Contains("broken", StringComparison.Ordinal));
    }

    [Fact]
    public void Summary_is_null_when_version_directories_exceed_the_package_limit()
    {
        Install(UserRoot);
        for (int i = 0; i < 260; i++)
            Directory.CreateDirectory(Path.Combine(UserRoot, "many", i.ToString("000", System.Globalization.CultureInfo.InvariantCulture)));
        var skipped = new List<string>();
        Assert.Null(StandardPackageStore.LibrarySummary(UserRoot, skipped));
        Assert.Contains("Too many", Assert.Single(skipped));
    }

    [Fact]
    public void Summary_sees_a_package_copied_into_an_existing_version_directory()
    {
        Install(UserRoot);
        string version = Path.Combine(UserRoot, "lib.late", PackageVersion);
        Directory.CreateDirectory(version);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6"]}""", StandardPackageStore.LibrarySummary(UserRoot)!.ToJsonString());
        // The copy finishes inside the version directory; the first-level directories keep their times.
        var directories = new[] { UserRoot, Path.Combine(UserRoot, "lib.late") };
        var times = directories.Select(Directory.GetLastWriteTimeUtc).ToArray();
        Write(version, (m, _) => m["id"] = "lib.late");
        for (int i = 0; i < directories.Length; i++) Directory.SetLastWriteTimeUtc(directories[i], times[i]);
        Assert.Equal("""{"enabled":["example.components@1.0.0:6","lib.late@1.0.0:6"]}""", StandardPackageStore.LibrarySummary(UserRoot)!.ToJsonString());
    }

    [Fact]
    public void Summary_is_served_from_memory_until_the_store_or_state_changes()
    {
        Install(UserRoot);
        string first = StandardPackageStore.LibrarySummary(UserRoot)!.ToJsonString();
        string version = Path.Combine(UserRoot, Id, PackageVersion), part = Path.Combine(version, "library.json");
        var directories = new[] { UserRoot, Path.Combine(UserRoot, Id), version };
        var times = directories.Select(Directory.GetLastWriteTimeUtc).ToArray();
        byte[] original = File.ReadAllBytes(part);
        File.WriteAllBytes(part, Encoding.UTF8.GetBytes("{malformed"));
        for (int i = 0; i < directories.Length; i++) Directory.SetLastWriteTimeUtc(directories[i], times[i]);
        var skipped = new List<string>();
        Assert.Equal(first, StandardPackageStore.LibrarySummary(UserRoot, skipped)!.ToJsonString());
        Assert.Empty(skipped);

        File.WriteAllBytes(part, original);
        Execute("disable");
        Assert.Null(StandardPackageStore.LibrarySummary(UserRoot));
    }

    [Fact]
    public void Summary_sees_a_removed_version_under_an_id_that_keeps_another_version()
    {
        Install(UserRoot);
        Write(Path.Combine(UserRoot, Id, "1.1.0"), (m, _) => m["version"] = "1.1.0");
        // Read twice: the second stamp is taken after the first walk opened the id directory.
        for (int i = 0; i < 2; i++)
            Assert.Equal("""{"enabled":["example.components@1.0.0:6","example.components@1.1.0:6"]}""",
                StandardPackageStore.LibrarySummary(UserRoot)!.ToJsonString());
        // Only the id directory changes; the store root's directory listing may still carry its old time.
        Assert.True((bool?)Execute("remove")["executed"]);
        Assert.Equal("""{"enabled":["example.components@1.1.0:6"]}""", StandardPackageStore.LibrarySummary(UserRoot)!.ToJsonString());
    }
}
