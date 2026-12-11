using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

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
        // Nesting depth counts keywords in code lines; a "$'" must not open a (* comment that hides END_IF.
        Assert.Equal(1, Nesting("""
                IF #running THEN #msg := 'x$'(* y'; END_IF;
                #count := 0; (* note *)
                IF #running THEN #count := 1; END_IF;
            """));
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
