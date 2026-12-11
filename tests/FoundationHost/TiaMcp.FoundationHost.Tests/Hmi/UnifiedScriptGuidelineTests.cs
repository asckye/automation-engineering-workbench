using Xunit;
using TiaMcp.Logic.Siemens;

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
    public void Awaits_in_for_init_or_update_are_not_blocking()
    {
        Assert.Empty(Analyze("async function f() { for (;; await tick()) {} }"));
        Assert.Empty(Analyze("async function f(d) { for (let t = await start(); Date.now() < d;) {} }"));
        Assert.Empty(Analyze("function* g(d) { for (;; yield d) {} }"));
    }

    [Fact]
    public void Polling_loops_that_call_work_are_not_blocking()
    {
        Assert.Empty(Analyze("while (Date.now() < deadline) { processNext(); }"));
        Assert.Empty(Analyze("while (!Tags(\"Ready\").Read()) { step(); }"));
        Assert.Equal("Date.now()", Single("while (Date.now() < deadline);", UnifiedScriptGuideline.Blocking).Symbol);
        Assert.Equal("Date.now()", Single("while (Date.now() < deadline) { n++; }", UnifiedScriptGuideline.Blocking).Symbol);
        Assert.Equal("Ready", Single("while (!Tags(\"Ready\").Read()) { const f = () => g(); }", UnifiedScriptGuideline.Blocking).Symbol);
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
    public void Regex_literal_cannot_hide_deep_nesting_from_the_guard()
    {
        // The hint mask reads /[/*]/ as the start of a block comment; the raw bracket count still sees the nesting.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var hits = UnifiedScriptGuideline.Analyze("var r = /[/*]/;\n" + new string('{', 262_000), out string? notParsed);
        Assert.Equal("Bracket nesting is deeper than 256; the script was not parsed.", notParsed);
        Assert.Empty(hits);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
    }

    [Fact]
    public void String_closers_between_levels_hidden_by_a_regex_literal_reach_the_parser()
    {
        // Residual: each level's opener is balanced by a closer in a string literal, and the regex literal hides the rest from the mask,
        // so both counts stay low; the parser then runs on its dedicated stack and the call still returns.
        string text = "var r = /[/*]/;\n" + string.Concat(Enumerable.Repeat("{\")\";", 50_000));
        Assert.True(text.Length <= 262_144);
        UnifiedScriptGuideline.Analyze(text, out string? notParsed);
        Assert.StartsWith("JavaScript parse failed (", notParsed, StringComparison.Ordinal);
        UnifiedScriptGuideline.Analyze("x = " + string.Concat(Enumerable.Repeat("(\")\",", 300)) + "1;", out string? masked);
        Assert.Equal("Bracket nesting is deeper than 256; the script was not parsed.", masked);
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
