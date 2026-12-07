using TiaMcpServer.Siemens;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class UnifiedScriptGuidelineTests
{
    private static List<UnifiedScriptGuideline.Hit> Analyze(string text)
    {
        var hits = UnifiedScriptGuideline.Analyze(text, out string? notParsed);
        Assert.Null(notParsed);
        return hits;
    }

    private static UnifiedScriptGuideline.Hit Single(string text, string rule) => Assert.Single(Analyze(text), h => h.Rule == rule);

    [Theory]
    [InlineData("for (let i = 0; i < n; i++) { Tags(\"A\").Read(); }", "for loop")]
    [InlineData("for (const k in o) { Tags(\"A\").Read(); }", "for...in loop")]
    [InlineData("for (const k of o) { Tags(\"A\").Read(); }", "for...of loop")]
    [InlineData("while (n-- > 0) { Tags(\"A\").Read(); }", "while loop")]
    [InlineData("do { Tags(\"A\").Read(); } while (n-- > 0);", "do...while loop")]
    [InlineData("o.map(x => Tags(\"A\").Read());", ".map() callback")]
    [InlineData("o.reduce(function (s, x) { return s + Tags(\"A\").Read(); }, 0);", ".reduce() callback")]
    public void Each_loop_kind_is_named(string text, string kind)
    {
        var hit = Assert.Single(Analyze(text));
        Assert.Equal(UnifiedScriptGuideline.TagInLoop, hit.Rule);
        Assert.Equal("A", hit.Symbol);
        Assert.Equal("Tags() is called once per iteration of the " + kind + " on line 1 (1 call in the loop). Read or write these tags together as "
            + "one tag set outside the loop.", hit.Message);
    }

    [Theory]
    [InlineData("for (const x of y) { HMIRuntime.Tags(x).Read(); }", 1)]
    [InlineData("for (const x of y) { obj.Tags(x).Read(); }", 0)]
    [InlineData("for (const x of y) { Tags.call(null, \"x\").Read(); }", 0)]
    [InlineData("for (const x of y) { HMIRuntime[\"Tags\"](\"x\").Read(); }", 0)]
    [InlineData("for (const x of y) { const read = () => Tags(x).Read(); }", 0)]
    [InlineData("for (const x of y) { const s = `${\"for(;;){}\"}`; }", 0)]
    public void Only_direct_tag_calls_in_the_loop_count(string text, int count) =>
        Assert.Equal(count, Analyze(text).Count(h => h.Rule == UnifiedScriptGuideline.TagInLoop));

    [Fact]
    public void A_literal_true_or_one_without_exit_is_endless()
    {
        var hit = Single("while (1) {}", UnifiedScriptGuideline.Blocking);
        Assert.Null(hit.Symbol);
        Assert.Equal("The while loop on line 1 has no exit and never awaits, so it keeps the script busy. Run the work from a timer or a tag change "
            + "event instead.", hit.Message);
        Single("while (true) { switch (x) { case 1: break; } }", UnifiedScriptGuideline.Blocking);
        Assert.Empty(Analyze("while (true) { if (x) break; }"));
        Assert.Empty(Analyze("a: while (true) { while (true) { break a; } }"));
        Assert.Empty(Analyze("while (true) { throw new Error(\"x\"); }"));
    }

    [Fact]
    public void Awaiting_and_yielding_loops_are_not_blocking()
    {
        Assert.Empty(Analyze("async function f(y) { for await (const x of y) {} }"));
        Assert.Empty(Analyze("async function f() { while (true) { await g(); } }"));
        Assert.Empty(Analyze("function* g(x) { while (true) { yield x; } }"));
    }

    [Fact]
    public void Clock_polling_names_the_first_clock_call()
    {
        var hit = Single("const t = performance.now();\nwhile (performance.now() - t < 5 && Date.now() > 0) {}", UnifiedScriptGuideline.Blocking);
        Assert.Equal(2, hit.Line);
        Assert.Equal("performance.now()", hit.Symbol);
        Assert.Equal("The while loop on line 2 waits by polling the clock (performance.now()), which keeps the script busy. Avoid busy-wait loops; "
            + "schedule the follow-up step instead.", hit.Message);
    }

    [Fact]
    public void Parse_status_is_reported()
    {
        UnifiedScriptGuideline.Analyze("export function A() { return /[a-z]+/.test(\"x\"); }", out string? parsed);
        Assert.Null(parsed);
        var hits = UnifiedScriptGuideline.Analyze("Dim x", out string? failed);
        Assert.StartsWith("JavaScript parse failed (", failed, StringComparison.Ordinal);
        Assert.Equal(UnifiedScriptGuideline.LegacyApi, Assert.Single(hits).Rule);
        Assert.Equal("info", hits[0].Severity);
    }
}
