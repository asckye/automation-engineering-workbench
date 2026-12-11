using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Engine.Tests.Shared;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

[Collection(BundleSelectionCollection.Name)]
public sealed class PlcStateMachineTests : IDisposable
{
    private static readonly string Repository = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
    private static readonly string Fixtures = Path.Combine(Repository, "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Fixtures");
    private readonly string directory = Directory.CreateTempSubdirectory("state-machines-").FullName;
    public void Dispose() => Directory.Delete(directory, true);

    private string Copy(string source, string? name = null)
    {
        string path = Path.Combine(directory, name ?? Path.GetFileName(source));
        File.Copy(Path.Combine(Fixtures, source), path);
        return path;
    }

    private void Body(string text, string file = "Cycle.scl") => File.WriteAllText(Path.Combine(directory, file),
        "FUNCTION_BLOCK \"Cycle\"\nVAR\n    state : Int;\nEND_VAR\nBEGIN\n" + text + "\nEND_FUNCTION_BLOCK\n");

    private JsonObject Query(string target = "", int offset = 0, int limit = 100) =>
        PlcOfflineReferences.Analyze(directory, "stateMachines", target, 10, offset, limit);

    private static JsonObject Row(JsonObject result) => Assert.Single(result["rows"]!.AsArray())!.AsObject();
    private static string[] Labels(JsonNode row) => row["states"]!.AsArray().Select(s => (string)s!["label"]!).ToArray();
    private static (string From, string To)[] Pairs(JsonNode row) => row["transitions"]!.AsArray()
        .Select(t => (t!["from"]!.GetValue<string>(), t["to"]!.GetValue<string>())).ToArray();

    [Fact]
    public void Three_step_cycle_has_exact_locations_and_diagram()
    {
        Copy("SemanticAudit/FB_CaseGood.xml");
        var result = Query();
        var row = Row(result);
        Assert.Equal("FB_CaseGood", (string?)row["block"]);
        Assert.Equal("FB_CaseGood.xml", (string?)row["file"]);
        Assert.Equal("state", (string?)row["variable"]);
        Assert.Equal("SCL", (string?)row["language"]);
        Assert.Equal("network", (string?)row["lineKind"]);
        Assert.Equal(1, (int?)row["network"]);
        Assert.False(row.ContainsKey("initial"));
        Assert.Equal(new[] { "0", "10", "20" }, Labels(row));
        Assert.Equal(new[] { 2, 3, 4 }, row["states"]!.AsArray().Select(s => (int)s!["line"]!));
        Assert.All(row["states"]!.AsArray(), s => Assert.False((bool?)s!["symbolic"]));
        Assert.Equal(new[] { ("0", "10"), ("10", "20"), ("20", "0"), ("ELSE", "0") }, Pairs(row));
        Assert.Equal(new[] { 2, 3, 4, 5 }, row["transitions"]!.AsArray().Select(t => (int)t!["line"]!));
        Assert.All(row["transitions"]!.AsArray(), t =>
        {
            Assert.Equal(1, (int?)t!["network"]);
            Assert.Equal((string?)t["to"], (string?)t["toText"]);
        });
        Assert.Empty(row["noExit"]!.AsArray());
        Assert.Empty(row["noEntry"]!.AsArray());
        Assert.False((bool?)row["truncated"]);
        Assert.Equal(0, (int?)row["unresolvedTransitions"]);
        Assert.Equal("stateDiagram-v2\nstate \"0\" as s_0\nstate \"10\" as s_1\nstate \"20\" as s_2\nstate \"ELSE\" as s_else\n" +
            "s_0 --> s_1 : L2\ns_1 --> s_2 : L3\ns_2 --> s_0 : L4\ns_else --> s_0 : L5", (string?)row["mermaid"]);
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Empty(result["skipped"]!.AsArray());
        Assert.False(result.ContainsKey("indexedBlocks") || result.ContainsKey("coverage") || result.ContainsKey("notRead"));
        Assert.Contains("start value of the state variable not read; the lowest step is assumed to be the start",
            result["notCovered"]!.AsArray().Select(s => (string)s!));
    }

    [Fact]
    public void Reset_before_case_and_else_in_split_machine_keep_their_lines()
    {
        Copy("StateMachines/FB_StepSequenceDemo.scl");
        var row = Row(Query());
        Assert.Equal(new[] { "0", "10", "20", "30" }, Labels(row));
        Assert.Equal(new[] { ("*", "0"), ("0", "10"), ("10", "20"), ("20", "30"), ("30", "0"), ("ELSE", "0") }, Pairs(row));
        Assert.Equal(new[] { 35, 39, 41, 43, 45, 47 }, row["transitions"]!.AsArray().Select(t => (int)t!["line"]!));
        Assert.Contains("state \"any state\" as s_any\ns_any --> s_0 : L35", (string)row["mermaid"]!);
    }

    [Theory]
    [InlineData("#Next")]
    [InlineData("#state + 10")]
    [InlineData("\"Next Step\"")]
    public void Unresolved_targets_keep_their_source_text_and_count_as_exits(string expression)
    {
        Body($"CASE #state OF\n0: #state := {expression};\nEND_CASE;");
        var row = Row(Query());
        var t = Assert.Single(row["transitions"]!.AsArray())!.AsObject();
        Assert.True(t.ContainsKey("to"));
        Assert.Null(t["to"]);
        Assert.Equal(expression, (string?)t["toText"]);
        Assert.Equal(1, (int?)row["unresolvedTransitions"]);
        Assert.Empty(row["noExit"]!.AsArray());
        Assert.Empty(row["undefinedTargets"]!.AsArray());
        Assert.EndsWith("state \"?\" as s_unknown\ns_0 --> s_unknown : L7", (string?)row["mermaid"]);
    }

    [Fact]
    public void Computed_targets_in_a_multi_state_machine_leave_no_entry_list_unchanged()
    {
        Body("CASE #state OF\n0: IF #start THEN #state := #state + 10; END_IF;\n10: IF #done THEN #state := #state + 10; END_IF;\n20: #state := 0;\nEND_CASE;");
        var row = Row(Query());
        Assert.Equal(2, (int?)row["unresolvedTransitions"]);
        Assert.Equal("[\"10\",\"20\"]", row["noEntry"]!.ToJsonString());
        Assert.Empty(row["noExit"]!.AsArray());
    }

    [Fact]
    public void Only_innermost_matching_case_owns_a_jump_and_repeated_edges_keep_their_first_line()
    {
        Body("""
            CASE #seq.Step OF
                0: CASE seq.Step OF
                    10: #seq.Step := 20;
                        #seq.Step := 20;
                END_CASE;
                20: #seq.Step := 0;
            END_CASE;
            """);
        var row = Row(Query());
        Assert.Equal("seq.Step", (string?)row["variable"]);
        Assert.Equal(new[] { ("10", "20"), ("10", "20"), ("20", "0") }, Pairs(row));
        Assert.Equal("stateDiagram-v2\nstate \"0\" as s_0\nstate \"10\" as s_1\nstate \"20\" as s_2\n" +
            "s_1 --> s_2 : L8\ns_2 --> s_0 : L11", (string?)row["mermaid"]);
    }

    [Fact]
    public void List_and_range_branches_resolve_targets_and_self_loops_are_neither_entries_nor_exits()
    {
        Body("""
            #state := 20;
            CASE #state OF
                10..15, 0: #state := 16#0C;
                20: ;
                30: #state := 30;
                40: #state := 99;
            END_CASE;
            """);
        var row = Row(Query());
        Assert.Equal(new[] { ("*", "20"), ("10..15", "10..15"), ("0", "10..15"), ("30", "30"), ("40", "99") }, Pairs(row));
        Assert.Equal("""["10..15","20","30","99"]""", row["noExit"]!.ToJsonString());
        Assert.Equal("""["30","40"]""", row["noEntry"]!.ToJsonString());
        Assert.Equal("""[{"value":99,"line":11}]""", row["undefinedTargets"]!.ToJsonString());
        Assert.True((bool?)row["states"]!.AsArray().Last()!["undeclared"]);
    }

    [Fact]
    public void Named_states_follow_numeric_states_and_keep_escaped_labels()
    {
        Copy("SemanticAudit/FB_CaseNamed.xml");
        var named = Row(Query());
        Assert.Equal(new[] { "10", "#Idle", "#Wait" }, Labels(named));
        Assert.True((bool?)named["states"]![1]!["symbolic"]);
        Body("CASE #state OF \"B<2>\": #state := 0; \"A>1\": ; 0: ; END_CASE;");
        var row = Row(Query("Cycle"));
        Assert.Equal(new[] { "0", "\"B<2>\"", "\"A>1\"" }, Labels(row));
        Assert.Contains("state \"#quot;B#lt;2#gt;#quot;\" as s_1", (string)row["mermaid"]!);
    }

    [Fact]
    public void Symbolic_targets_match_declared_labels_and_preserve_assignment_spelling()
    {
        Body("""
            CASE #state OF
                0: #state := #wAiT;
                Wait: #state := rUn;
                #Run: #state := #Missing;
            END_CASE;
            CASE #state OF #WAIT: #state := 0; END_CASE;
            """);
        var row = Row(Query());
        Assert.Equal(new[] { "0", "Wait", "#Run" }, Labels(row));
        var transitions = row["transitions"]!.AsArray();
        Assert.Equal(new[] { "0", "Wait", "#Run", "Wait" }, transitions.Select(t => (string?)t!["from"]));
        Assert.Equal(new string?[] { "Wait", "#Run", null, "0" }, transitions.Select(t => (string?)t!["to"]));
        Assert.Equal(new[] { "#wAiT", "rUn", "#Missing", "0" }, transitions.Select(t => (string?)t!["toText"]));
        Assert.Empty(row["noEntry"]!.AsArray());
        Assert.Equal(1, (int?)row["unresolvedTransitions"]);
        Assert.Contains("s_0 --> s_1 : L7\ns_1 --> s_2 : L8", (string)row["mermaid"]!);
    }

    [Fact]
    public void Unassigned_and_unparseable_selectors_and_unterminated_cases_are_skipped()
    {
        Copy(Path.Combine(Repository, "content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_SCL_E2E.xml"));
        Body("CASE #state + 1 OF 0: #state := 1; END_CASE;\nCASE #state OF 1: #state := 2;");
        var result = Query();
        Assert.Empty(result["rows"]!.AsArray());
        var skips = result["skipped"]!.AsArray();
        Assert.Equal(3, skips.Count);
        Assert.Contains(skips, r => (string?)r!["reason"] == "CASE selector is not a plain variable.");
        Assert.Contains(skips, r => (string?)r!["reason"] == "CASE starting on line 7 is missing END_CASE.");
        var skip = Assert.Single(skips, r => (string?)r!["reason"] == "selector not assigned in this block");
        Assert.Equal("MCPVerify_FC_SCL_E2E", (string?)skip!["block"]);
        Assert.Equal("MCPVerify_FC_SCL_E2E.xml", (string?)skip["file"]);
        Assert.True((int)skip["line"]! > 0);
    }

    [Theory]
    [InlineData(".scl", "TYPE Second")]
    [InlineData(".s7dcl", "TYPE\n\"Second\" : STRUCT")]
    [InlineData(".scl", "FUNCTION \"Second\" : Void")]
    [InlineData(".scl", "ORGANIZATION_BLOCK\n\"Second\"")]
    [InlineData(".s7dcl", "DATA_BLOCK \"Second\"")]
    public void Multi_declaration_sources_are_skipped(string extension, string second)
    {
        string file = "Multi" + extension;
        Body("CASE #state OF 0: #state := 1; END_CASE;", file);
        File.AppendAllText(Path.Combine(directory, file), "// FUNCTION_BLOCK Comment\n" + second + "\n");
        var result = Query();
        Assert.Empty(result["rows"]!.AsArray());
        var skip = Assert.Single(result["skipped"]!.AsArray());
        Assert.Equal("source declares more than one block; export one block per file", (string?)skip!["reason"]);
        Assert.Equal(9, (int?)skip["line"]);
        Assert.Empty(result["failures"]!.AsArray());
    }

    [Fact]
    public void Static_members_named_Type_and_Function_do_not_start_another_block()
    {
        File.WriteAllText(Path.Combine(directory, "Members.scl"), """
            FUNCTION_BLOCK "Members"
            VAR
                Type : Int;
                Function : Bool;
            END_VAR
            BEGIN
                CASE #Type OF
                    0: IF
                        Function AND TRUE
                    THEN #Type := 1; END_IF;
                    1: #Type := 0;
                END_CASE;
            END_FUNCTION_BLOCK
            """);
        var result = Query();
        Assert.Empty(result["skipped"]!.AsArray());
        Assert.Empty(result["failures"]!.AsArray());
        var row = Row(result);
        Assert.Equal("Type", (string?)row["variable"]);
        Assert.Equal(new[] { ("0", "1"), ("1", "0") }, Pairs(row));
    }

    [Theory]
    [InlineData(".scl", "Function : Bool;")]
    [InlineData(".s7dcl", "TYPE\n// missing name")]
    public void A_top_level_header_requires_a_name(string extension, string header)
    {
        string file = "Header" + extension;
        Body("CASE #state OF 0: #state := 0; END_CASE;", file);
        File.AppendAllText(Path.Combine(directory, file), header);
        var result = Query();
        Assert.Equal("Cycle", (string?)Row(result)["block"]);
        Assert.Empty(result["skipped"]!.AsArray());
    }

    [Fact]
    public void A_split_first_header_ends_before_the_second_top_level_declaration()
    {
        File.WriteAllText(Path.Combine(directory, "Multiple.scl"), """
            ORGANIZATION_BLOCK
                "Main"
            BEGIN
            END_ORGANIZATION_BLOCK
            FUNCTION_BLOCK "Second"
            BEGIN
                CASE #state OF 0: #state := 0; END_CASE;
            END_FUNCTION_BLOCK
            """);
        var result = Query();
        Assert.Empty(result["rows"]!.AsArray());
        var skipped = Assert.Single(result["skipped"]!.AsArray());
        Assert.Equal(5, (int?)skipped!["line"]);
        Assert.Equal("source declares more than one block; export one block per file", (string?)skipped["reason"]);
    }

    [Theory]
    [InlineData("StateMachines/CaseCycle.s7dcl")]
    [InlineData("SemanticAudit/FB_Text.scl")]
    public void SimaticML_wins_only_when_it_supplies_a_structured_text_network(string text)
    {
        string xml = Copy("SemanticAudit/FB_CaseGood.xml", "Shared.xml");
        string sibling = Copy(text, "Shared" + Path.GetExtension(text));
        Assert.Equal("Shared.xml", (string?)Row(Query())["file"]);
        var document = XDocument.Load(xml);
        document.Descendants("SW.Blocks.CompileUnit").Remove();
        document.Save(xml);
        Assert.Equal(Path.GetFileName(sibling), (string?)Row(Query())["file"]);
    }

    [Fact]
    public void Sd_wins_over_external_scl_until_a_sibling_SimaticML_supplies_a_network()
    {
        Copy("SemanticAudit/FB_Text.scl", "Shared.scl");
        Copy("StateMachines/CaseCycle.s7dcl", "Shared.s7dcl");
        Assert.Equal("Shared.s7dcl", (string?)Row(Query())["file"]);
        string xml = Copy("SemanticAudit/FB_CaseGood.xml", "Shared.xml");
        Assert.Equal("Shared.xml", (string?)Row(Query())["file"]);
        var document = XDocument.Load(xml);
        document.Descendants("SW.Blocks.CompileUnit").Remove();
        document.Save(xml);
        Assert.Equal("Shared.s7dcl", (string?)Row(Query())["file"]);
    }

    [Fact]
    public void Three_formats_agree_on_cycles_and_report_their_own_line_coordinates()
    {
        Copy("SemanticAudit/FB_CaseGood.xml");
        Copy("StateMachines/CaseCycle.s7dcl");
        Body("CASE state OF 0: state := 10; 10: state := 20; 20: state := 0; ELSE state := 0; END_CASE;");
        var result = Query();
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Equal(3, (int?)result["rowCount"]);
        foreach (var row in result["rows"]!.AsArray())
        {
            Assert.Equal(new[] { "0", "10", "20" }, Labels(row!));
            Assert.Equal(new[] { ("0", "10"), ("10", "20"), ("20", "0"), ("ELSE", "0") }, Pairs(row!));
            bool xml = ((string)row!["file"]!).EndsWith(".xml", StringComparison.Ordinal);
            Assert.Equal(xml ? "network" : "file", (string?)row["lineKind"]);
            Assert.All(row["transitions"]!.AsArray(), t => Assert.Equal(xml ? 1 : (int?)null, (int?)t!["network"]));
        }
    }

    [Fact]
    public void Cases_in_distinct_structured_text_units_merge_and_keep_their_network_numbers()
    {
        string file = Copy("SemanticAudit/FB_CaseGood.xml");
        var document = XDocument.Load(file);
        var unit = document.Descendants("SW.Blocks.CompileUnit").Single();
        var graphical = new XElement(unit);
        graphical.Descendants("NetworkSource").Single().ReplaceNodes(new XElement("FlgNet"));
        unit.AddAfterSelf(graphical, new XElement(unit));
        document.Save(file);
        var row = Row(Query());
        Assert.Equal(1, (int?)row["network"]);
        Assert.Equal(new[] { 1, 1, 1, 1, 3, 3, 3, 3 }, row["transitions"]!.AsArray().Select(t => (int)t!["network"]!));
        Assert.Equal(4, ((string)row["mermaid"]!).Split('\n').Count(line => line.Contains(" --> ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Blocks_without_case_return_an_empty_page()
    {
        foreach (string kind in new[] { "OB", "FB" })
            File.WriteAllText(Path.Combine(directory, kind + ".xml"),
                $"<Document><SW.Blocks.{kind}><AttributeList><Name>{kind}</Name></AttributeList></SW.Blocks.{kind}></Document>");
        var result = Query();
        Assert.Empty(result["rows"]!.AsArray());
        Assert.Empty(result["skipped"]!.AsArray());
        Assert.Empty(result["failures"]!.AsArray());
        Assert.Equal(0, (int?)result["rowCount"]);
        Assert.False((bool?)result["hasMore"]);
    }

    [Fact]
    public void Diagram_caps_keep_full_counts_and_only_draw_edges_with_declared_nodes()
    {
        Body("CASE state OF\n" + string.Join("\n", Enumerable.Range(0, 250).Select(i => $"{i}: state := {(i + 1) % 250};")) + "\nEND_CASE;");
        var row = Row(Query());
        Assert.True((bool?)row["truncated"]);
        Assert.Equal(250, (int?)row["stateCount"]);
        Assert.Equal(250, (int?)row["transitionCount"]);
        string[] lines = ((string)row["mermaid"]!).Split('\n');
        Assert.Equal(200, lines.Count(s => s.StartsWith("state \"", StringComparison.Ordinal)));
        Assert.Equal(199, lines.Count(s => s.Contains(" --> ", StringComparison.Ordinal)));
        Assert.DoesNotContain(lines, line => line.Contains("s_200", StringComparison.Ordinal));

        Body("CASE state OF\n" + string.Join("\n", Enumerable.Range(0, 40).Select(i =>
            i + ": " + string.Join(" ", Enumerable.Range(0, 40).Select(j => $"state := {j};")))) + "\nEND_CASE;");
        row = Row(Query());
        Assert.True((bool?)row["truncated"]);
        Assert.Equal(1600, (int?)row["transitionCount"]);
        Assert.Equal(1000, ((string)row["mermaid"]!).Split('\n').Count(s => s.Contains(" --> ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Transitions_are_capped_and_flagged()
    {
        Body("CASE state OF " + string.Join(",", Enumerable.Range(0, 2500)) + ": state := nextStep; END_CASE;");
        var row = Row(Query());
        var transitions = row["transitions"]!.AsArray();
        Assert.Equal(2000, transitions.Count);
        Assert.Equal("1999", (string?)transitions.Last()!["from"]);
        Assert.Equal(2500, (int?)row["transitionCount"]);
        Assert.True((bool?)row["transitionsTruncated"]);
        Assert.Equal(2500, (int?)row["unresolvedTransitions"]);
        Assert.Empty(row["noExit"]!.AsArray());

        Body("CASE state OF 0: state := 0; END_CASE;");
        Assert.False(Row(Query()).ContainsKey("transitionsTruncated"));
    }

    [Fact]
    public void A_user_state_named_like_the_any_state_node_does_not_fail()
    {
        Body("state := 1; CASE state OF 1: state := 2; *: state := 1; END_CASE;");
        var result = Query();
        Assert.Empty(result["failures"]!.AsArray());
        var row = Row(result);
        Assert.Equal(new[] { ("*", "1"), ("1", "2"), ("*", "1") }, Pairs(row));
        Assert.Equal("stateDiagram-v2\nstate \"1\" as s_0\nstate \"2\" as s_1\nstate \"*\" as s_2\nstate \"any state\" as s_any\n" +
            "s_any --> s_0 : L6\ns_0 --> s_1 : L6\ns_2 --> s_0 : L6", (string?)row["mermaid"]);
    }

    [Fact]
    public void Mermaid_labels_fold_line_breaks()
    {
        Assert.Equal("A B C", PlcDocumentationLogic.MermaidLabel("A\r\n\tB\tC"));
        Assert.Equal(" #lt;#quot;\\#gt; ", PlcDocumentationLogic.MermaidLabel("\n<\"\\>\r"));
        Body("CASE #state OF\n#A ..\n#B: #state := 0;\nEND_CASE;");
        var row = Row(Query());
        Assert.Contains("#A ..\n#B", Labels(row));
        Assert.Contains("state \"#A .. #B\" as s_1\n", (string)row["mermaid"]!);
    }

    [Theory]
    [InlineData("arr[1] := TOD#12:30:00;")]
    [InlineData("\"DB\".a[i] := DT#2024-01-01-12:00:00;")]
    [InlineData("WHILE t < TOD#12:00:00 DO x := 1; END_WHILE;")]
    [InlineData("REPEAT x := 1; UNTIL t > DTL#2008-12-16-20:30:20.250 END_REPEAT;")]
    [InlineData("x := T#1h2m3s; x := LTIME#5ms; x := DINT#5;")]
    public void Time_literals_are_not_labels(string statement)
    {
        Body($"""
            CASE state OF
                0: ;
                    {statement}
                    state := DINT#5;
                LINT#5, SINT#6, UDINT#7: state := 0;
            END_CASE;
            """);
        var row = Row(Query());
        Assert.Equal(new[] { "0", "5", "6", "7" }, Labels(row));
        Assert.Equal(new[] { ("0", "5"), ("5", "0"), ("6", "0"), ("7", "0") }, Pairs(row));
    }

    [Fact]
    public void Goto_labels_inside_branches_are_not_case_labels()
    {
        File.WriteAllText(Path.Combine(directory, "Cycle.s7dcl"), """
            FUNCTION_BLOCK "Cycle"
                VAR
                    state : Int;
                END_VAR
                { S7_Language := "SCL" }
                NETWORK
                    CASE state OF 0: x := 1; Done: state := 1; 1: state := 0; END_CASE;
                END_NETWORK
                { S7_Language := "SCL" }
                NETWORK
                    GOTO dOnE;
                END_NETWORK
            END_FUNCTION_BLOCK
            """);
        var row = Row(Query());
        Assert.Equal(new[] { "0", "1" }, Labels(row));
        Assert.Equal(new[] { ("0", "1"), ("1", "0") }, Pairs(row));
    }

    [Theory]
    [InlineData("REGION Step 10: Wait\nstate := 1;\nEND_REGION\n1: state := 0;")]
    [InlineData("REGION Step 10: Wait\nstate := 1;\nEND_REGION 1: state := 0;")]
    [InlineData("state := 1;\nREGION Init (* note\n*) 1: state := 0;\nEND_REGION")]
    public void Region_titles_are_not_case_labels(string statements)
    {
        Body($"""
            CASE state OF
                0: x := 1;
                    {statements}
            END_CASE;
            """);
        var row = Row(Query());
        Assert.Equal(new[] { "0", "1" }, Labels(row));
        Assert.Equal(new[] { ("0", "1"), ("1", "0") }, Pairs(row));
    }

    [Fact]
    public void SimaticML_renders_jump_labels_and_keeps_region_contents_in_their_case_branch()
    {
        string file = Copy("StateMachines/FB_RegionJump.xml");
        var network = XDocument.Load(file).Descendants().Single(e => e.Name.LocalName == "StructuredText");
        var lines = OfflineAnalysisLogic.RenderStructuredText(network, out _);
        Assert.Contains("0: GOTO Done;", lines);
        Assert.Contains("REGION Step 10: Wait", lines);
        Assert.Contains("Done: #state := 1;", lines);

        var row = Row(Query());
        Assert.Equal("network", (string?)row["lineKind"]);
        Assert.Equal(new[] { "0", "1" }, Labels(row));
        Assert.Equal(new[] { ("0", "1"), ("1", "0") }, Pairs(row));
        Assert.Equal(new[] { 4, 6 }, row["transitions"]!.AsArray().Select(t => (int)t!["line"]!));
    }

    [Fact]
    public void Target_matches_exact_block_or_file_basename_and_paging_counts_machines()
    {
        Copy("SemanticAudit/FB_Case.xml", "first.xml");
        Copy("SemanticAudit/FB_Text.scl", "second.scl");
        Assert.Equal("FB_Case", (string?)Row(Query("FIRST"))["block"]);
        Assert.Equal("second.scl", (string?)Row(Query("fb_text"))["file"]);
        Assert.Empty(Query("FB_")["rows"]!.AsArray());
        var page = Query(limit: 1);
        Assert.True((bool?)page["hasMore"]);
        Assert.Equal("first.xml", (string?)Row(page)["file"]);
        page = Query(offset: 1, limit: 1);
        Assert.Equal(2, (int?)page["rowCount"]);
        Assert.Equal(1, (int?)page["offset"]);
        Assert.False((bool?)page["hasMore"]);
        Assert.Equal("second.scl", (string?)Row(page)["file"]);
    }

    [Fact]
    public void Parse_failures_leave_other_blocks_queryable()
    {
        Copy("SemanticAudit/FB_Text.scl");
        File.WriteAllText(Path.Combine(directory, "Broken.xml"), "<Document>");
        var result = Query();
        Assert.Equal("FB_Text", (string?)Row(result)["block"]);
        var failure = Assert.Single(result["failures"]!.AsArray());
        Assert.Equal("Broken.xml", (string?)failure!["file"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)failure["reason"]));
    }

    [Fact]
    public void A_malformed_preferred_source_reports_its_file_and_allows_a_readable_sibling()
    {
        File.WriteAllText(Path.Combine(directory, "Shared.s7dcl"), "NETWORK\nEND_NETWORK");
        Copy("SemanticAudit/FB_Text.scl", "Shared.scl");
        var result = Query();
        Assert.Equal("Shared.scl", (string?)Row(result)["file"]);
        var failure = Assert.Single(result["failures"]!.AsArray());
        Assert.Equal("Shared.s7dcl", (string?)failure!["file"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)failure["reason"]));
    }

    [Theory, MemberData(nameof(B3HostPortsTests.Releases), MemberType = typeof(B3HostPortsTests))]
    public async Task Each_release_serves_the_enum_and_executes_its_example_on_text_only_exports(string release)
    {
        Copy("SemanticAudit/FB_Text.scl");
        using var host = new DiscoveryFixture(release);
        var tool = host.Tools.Single(t => t.ProtocolTool.Name == "AnalyzePlcReferences").ProtocolTool;
        Assert.Contains(tool.InputSchema.GetProperty("properties").GetProperty("action").GetProperty("enum").EnumerateArray(),
            v => v.GetString() == "stateMachines");
        var usage = await host.Call("GetToolUsage", new { toolName = "AnalyzePlcReferences", operation = "stateMachines" });
        Assert.True((bool?)usage["ok"], usage["error"]?.ToJsonString());
        var args = usage["data"]!["example"]!["request"]!["params"]!["arguments"]!.AsObject();
        Assert.Equal("stateMachines", (string?)args["action"]);
        args["sourceDirectory"] = directory;
        var response = await host.Call("AnalyzePlcReferences", args);
        Assert.True((bool?)response["ok"], response["error"]?.ToJsonString());
        Assert.Equal("FB_Text", (string?)Row(response["data"]!["evidence"]!["data"]!.AsObject())["block"]);
    }
}
