using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using Xunit;
using TiaMcpServer.ModelContextProtocol;

// Lexical reading of SCL text shared by the lint, the nesting depth and the preflight syntax check (GitHub issue #24).
[Collection(BundleSelectionCollection.Name)]
public sealed class SclLexicalScanTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("scl-lexical-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    private static string Block(string body) => """
        FUNCTION_BLOCK "FB_Lexical"
        { S7_Optimized_Access := 'TRUE' }
        VERSION : 0.1
           VAR
              running : Bool;
              valveOpen : Bool;
              msg : String;
              count : Int;
           END_VAR

        BEGIN

        """ + body + "\nEND_FUNCTION_BLOCK\n";

    private const string RegionTitles = """
            REGION Outputs for HMI
                IF #running THEN
                    #count := #count + 1;
                END_IF;
            END_REGION

            REGION Check if motor running
                #running := #valveOpen;
            END_REGION

            REGION Function check
                #count := 0;
            END_REGION
        """;

    private const string SlashComments = """
            REGION Valve
                /* check if valve is open */
                #valveOpen := #running;
                /* multi-line comment
                   IF this were code it would never close
                   FOR every WHILE */
                IF #valveOpen THEN /* inline IF */ #count := 1; END_IF;
            END_REGION
        """;

    private const string DollarEscapes = """
            REGION Messages
                IF #running THEN #msg := 'Don$'t stop'; END_IF;
                #msg := 'It$'s IF time';
                IF #running THEN #msg := 'x$'(* y'; END_IF;
            END_REGION
        """;

    private static List<PlcDocumentationLogic.LintFinding> Errors(string source) =>
        PlcDocumentationLogic.LintScl(source).Where(f => f.Severity == "error").ToList();

    private int? Nesting(string body)
    {
        string path = Path.Combine(root, "FB_Lexical.scl");
        File.WriteAllText(path, Block(body));
        return OfflineAnalysisLogic.ParseFile(path).MaxNesting;
    }

    [Fact]
    public void Region_titles_with_keywords_are_free_text_for_the_lint()
    {
        Assert.Empty(Errors(Block(RegionTitles)));
    }

    [Fact]
    public void Region_titles_with_keywords_do_not_inflate_nesting_depth()
    {
        Assert.Equal(1, Nesting(RegionTitles));
        Assert.Equal(1, OfflineAnalysisLogic.MaxNesting(new[]
        {
            "REGION Outputs for HMI", "IF #running THEN", "#count := 1;", "END_IF;", "END_REGION",
            "REGION Wait while FOR loop runs", "END_REGION", "IF #running THEN", "END_IF;",
        }));
    }

    [Fact]
    public void Slash_star_comments_are_comments_for_the_lint_and_nesting_depth()
    {
        Assert.Empty(Errors(Block(SlashComments)));
        Assert.Equal(1, Nesting(SlashComments));
    }

    [Fact]
    public void Unclosed_slash_star_comment_reports_SCL013_with_its_delimiter()
    {
        var finding = Assert.Single(Errors(Block("    /* never closed\n    #count := 1;")), f => f.Rule == "SCL013");
        Assert.Contains("'/*'", finding.Message);
    }

    [Fact]
    public void Comment_closes_only_on_its_own_delimiter()
    {
        Assert.Single(Errors(Block("    (* stays open */\n    #count := 1;")), f => f.Rule == "SCL013");
        Assert.Single(Errors(Block("    /* stays open *)\n    #count := 1;")), f => f.Rule == "SCL013");
    }

    [Fact]
    public void Dollar_quote_does_not_end_a_string()
    {
        Assert.Empty(Errors(Block(DollarEscapes)));
        Assert.Equal(1, Nesting(DollarEscapes));
        // A "$'" must not open a (* comment that hides END_IF.
        Assert.Equal(1, Nesting("""
                IF #running THEN #msg := 'x$'(* y'; END_IF;
                #count := 0; (* note *)
                IF #running THEN #count := 1; END_IF;
            """));
    }

    [Fact]
    public void Keywords_inside_string_literals_do_not_nest()
    {
        Assert.Equal(1, OfflineAnalysisLogic.MaxNesting(new[]
        {
            "#msg := 'IF time';", "#count := \"FOR data\".WHILE_x;", "#msg := 'Don$'t CASE';", "IF #running THEN", "END_IF;",
        }));
    }

    [Fact]
    public void Region_titles_are_free_text_for_brackets_and_empty_statements()
    {
        var findings = PlcDocumentationLogic.LintScl(Block("""
                REGION Motor (left
                    #count := 1;
                END_REGION
                REGION Wait;; then [go
                    #count := 2;
                END_REGION
            """));
        Assert.DoesNotContain(findings, f => f.Rule is "SCL002" or "SCL009" || f.Severity == "error");
    }

    [Fact]
    public void Stl_and_simatic_sd_text_keep_slash_star_as_code()
    {
        var state = OfflineAnalysisLogic.BlockComment.None;
        var code = OfflineAnalysisLogic.StripComments("L 1 /* x", ref state, out var comment, simaticSd: true);
        Assert.Equal(("L 1 /* x", OfflineAnalysisLogic.BlockComment.None, ""), (code, state, comment));
        Assert.Equal("T MW 10 */", OfflineAnalysisLogic.StripComments("T MW 10 */", ref state, out _, simaticSd: true));
        Assert.Equal("L 1 ", OfflineAnalysisLogic.StripComments("L 1 (* x *)", ref state, out comment, simaticSd: true));
        Assert.Equal((OfflineAnalysisLogic.BlockComment.None, " x  "), (state, comment));
        Assert.Equal("L 1 ", OfflineAnalysisLogic.StripComments("L 1 /* x", ref state, out _));
        Assert.Equal(OfflineAnalysisLogic.BlockComment.Slash, state);
    }

    [Fact]
    public void Slash_star_comments_are_not_state_transitions()
    {
        File.WriteAllText(Path.Combine(root, "Cycle.scl"), """
            FUNCTION_BLOCK "Cycle"
            VAR
                state : Int;
            END_VAR
            BEGIN
            CASE #state OF
                0: /* #state := 9; */ #state := 1;
                1: #state := 0;
            END_CASE;
            END_FUNCTION_BLOCK
            """);
        var result = PlcOfflineReferences.Analyze(root, "stateMachines", "", 10, 0, 100);
        var row = Assert.Single(result["rows"]!.AsArray())!.AsObject();
        Assert.Equal(new[] { "0", "1" }, row["states"]!.AsArray().Select(s => (string)s!["label"]!));
        Assert.DoesNotContain(row["transitions"]!.AsArray(), t => (string?)t!["to"] == "9");
    }

    [Fact]
    public void Comment_only_line_that_closes_one_comment_and_opens_another_keeps_the_new_opener()
    {
        File.WriteAllText(Path.Combine(root, "Cycle.scl"), """
            FUNCTION_BLOCK "Cycle"
            VAR
                state : Int;
            END_VAR
            BEGIN
            CASE #state OF
                0: #state := 1; /* note
            */ (*
                   #state := 9; *)
                1: #state := 0;
            END_CASE;
            END_FUNCTION_BLOCK
            """);
        var result = PlcOfflineReferences.Analyze(root, "stateMachines", "", 10, 0, 100);
        var row = Assert.Single(result["rows"]!.AsArray())!.AsObject();
        Assert.Equal(new[] { ("0", "1"), ("1", "0") }, row["transitions"]!.AsArray()
            .Select(t => (t!["from"]!.GetValue<string>(), t["to"]!.GetValue<string>())));
    }

    [Fact]
    public void Only_a_leading_REGION_word_in_any_case_starts_a_title()
    {
        Assert.Equal(-1, OfflineAnalysisLogic.RegionTitleStart("REGIONAL_x := 1;"));
        Assert.Equal(1, OfflineAnalysisLogic.MaxNesting(new[] { "REGIONAL_x := 1; IF #running THEN", "END_IF;" }));
        Assert.Single(Errors(Block("    REGIONAL_x := (1;")), f => f.Rule == "SCL002");

        Assert.Equal(10, OfflineAnalysisLogic.RegionTitleStart("    region Title"));
        Assert.Empty(Errors(Block("    region Outputs for HMI (left\n        #count := 1;\n    end_region")));

        var findings = PlcDocumentationLogic.LintScl(Block("    REGION\n        #count := 1;\n    END_REGION"));
        Assert.Single(findings, f => f.Rule == "SCL012");
        Assert.DoesNotContain(findings, f => f.Severity == "error");
    }

    [Fact]
    public void Quoted_identifier_containing_comment_delimiters_does_not_open_a_comment()
    {
        var source = Block("    IF \"DB/*1\".ready THEN\n        #count := \"Data(*x\".value;\n    END_IF;");
        Assert.Empty(Errors(source));
        Assert.Equal(1, Nesting("    IF \"DB/*1\".ready THEN #count := 1; END_IF;\n    #count := \"a*/\".b;\n    IF #running THEN #count := 2; END_IF;"));
    }

    [Fact]
    public void Preflight_syntax_check_passes_on_region_titles_slash_comments_and_dollar_escapes()
    {
        File.WriteAllText(Path.Combine(root, "FB_Lexical.scl"), Block(RegionTitles + "\n" + SlashComments + "\n" + DollarEscapes));
        var report = EngineeringQualityAudit.Audit(root, "[]", "", 100, preflight: true);
        var syntax = Assert.Single(report["preflight"]!["checks"]!.AsArray(), c => (string?)c!["id"] == "syntax")!;
        Assert.Equal("passed", (string?)syntax["status"]);
        Assert.DoesNotContain(report["findings"]!.AsArray().OfType<JsonObject>(), f => ((string?)f["rule"])?.StartsWith("SCL0") == true
            && (string?)f["severity"] is "error" or "warning");
    }
}
