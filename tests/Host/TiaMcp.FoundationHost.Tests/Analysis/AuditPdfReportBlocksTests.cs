using System.Diagnostics;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using Xunit;

// The PDF renderer needs ReportLab, which the test runtime lacks; this checks the pure text blocks the renderer lays out.
public sealed class AuditPdfReportBlocksTests
{
    private const string Script = "import json,sys\np=sys.argv[1]\nm={'__name__':'bridge','__file__':p}\n" +
        "exec(compile(open(p,encoding='utf-8').read(),p,'exec'),m)\nprint(json.dumps(m['audit_report_blocks'](json.loads(sys.argv[2]))))";
    private static readonly string[] Keys = { "filesFound", "filesInspected", "blocksInspected", "totalFindings", "dataComplete", "qualityPassed", "scope" };

    private static string[][] Blocks(JsonObject report)
    {
        var start = new ProcessStartInfo(Path.Combine(DecoderRuntimeFixture.Ensure(), "python.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-I", "-X", "utf8", "-c", Script,
            Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "content", "scripts", "ecosystem", "plc_tools_bridge.py"), report.ToJsonString() })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        bool exited = process.WaitForExit(60_000);
        if (!exited) process.Kill(true);
        Assert.True(exited, "The bridge did not exit within 60 s.");
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.Result);
        return JsonNode.Parse(output.Result)!.AsArray().Select(b => b!.AsArray().Select(t => (string)t!).ToArray()).ToArray();
    }

    private static JsonObject Report() => new()
    {
        ["filesFound"] = 2, ["filesInspected"] = 2, ["blocksInspected"] = 1, ["totalFindings"] = 1, ["dataComplete"] = true, ["qualityPassed"] = false,
        ["scope"] = "Only supplied export documents.",
        ["findings"] = new JsonArray(new JsonObject { ["file"] = "FB_A.xml", ["rule"] = "block-comment" }),
        ["failures"] = new JsonArray(), ["rules"] = new JsonArray(new JsonObject { ["id"] = "r1", ["status"] = "evaluated" })
    };

    private static string[][] Expected(params string[][] middle) =>
        new[] { new[] { "Title", "Engineering quality report" } }
            .Concat(Keys.Select(k => new[] { "BodyText", k + ": " + k switch {
                "filesFound" or "filesInspected" => "2", "blocksInspected" or "totalFindings" => "1", "dataComplete" => "True",
                "qualityPassed" => "False", _ => "Only supplied export documents." } }))
            .Concat(middle)
            .Concat(new[] {
                new[] { "Heading2", "findings" }, new[] { "BodyText", """{"file": "FB_A.xml", "rule": "block-comment"}""" },
                new[] { "Heading2", "failures" }, new[] { "Heading2", "rules" }, new[] { "BodyText", """{"id": "r1", "status": "evaluated"}""" } })
            .ToArray();

    [Fact]
    public void Report_without_preflight_keeps_the_original_order()
    {
        Assert.Equal(Expected(), Blocks(Report()));
    }

    [Fact]
    public void Preflight_section_comes_between_the_keys_and_the_findings()
    {
        var report = Report();
        report["preflight"] = JsonNode.Parse("""
            {"passed":false,"checks":[{"id":"semantic","status":"passed","findings":0},
             {"id":"libraryContracts","status":"failed","findings":1,"notRun":["pin types of SCL and text calls","x"]}],
             "notRun":["xsd: no schemaDirectory"]}
            """);
        report["semanticScope"] = JsonNode.Parse("""{"semanticRules":true}""");
        Assert.Equal(Expected(
            new[] { "Heading2", "preflight" }, new[] { "BodyText", "passed: False" },
            new[] { "BodyText", "semantic: passed, findings 0" },
            new[] { "BodyText", "libraryContracts: failed, findings 1, not run: pin types of SCL and text calls; x" },
            new[] { "BodyText", "notRun: xsd: no schemaDirectory" },
            new[] { "BodyText", """semanticScope: {"semanticRules": true}""" }), Blocks(report));
    }
}
