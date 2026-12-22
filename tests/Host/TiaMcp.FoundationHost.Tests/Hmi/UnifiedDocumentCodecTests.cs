using TiaMcp.PlcWorker.Siemens.Services;
using TiaMcp.Tests.Shared;
using Xunit;

// The rows of the Unified YAML reader, and self-referencing YAML (GHSA-r5w3-c3gf-w53h). A stack overflow ends the process, so those
// inputs run in a child, TiaMcp.UnifiedYaml.Fixture, on .NET Framework 4.8 like the worker.
public sealed class UnifiedDocumentCodecTests
{
    private static string Describe(Dictionary<string, object?> row) => row["status"] is "ok"
        ? row["path"] + " = " + row["value"] + " @" + row["line"] + ":" + row["column"] + " " + row["nativeType"]
        : row["path"] + " " + row["status"] + " " + row["code"];

    private static string[] Rows(string yaml) => UnifiedDocumentCodec.Document(yaml, "f", ".yml").Select(Describe).ToArray();

    [Fact]
    public void Plain_mappings_and_sequences_give_one_row_per_scalar() => Assert.Equal(new[] {
        "f/documents/0/ScriptModules/Status/ScriptFile = Status.hmi.js @3:17 ?",
        "f/documents/0/ScriptModules/中文 = 值 @4:9 ?",
        "f/documents/0/list/[0] = 1 @6:3 ?",
        "f/documents/0/list/[1]/a%2Fb = one\ntwo\n @7:8 ?"
    }, Rows("ScriptModules:\n  Status:\n    ScriptFile: Status.hmi.js\n  \"中文\": '值'\nlist:\n- 1\n- a/b: |\n    one\n    two\n"));

    [Fact]
    public void Every_document_of_a_stream_is_read() => Assert.Equal(new[] {
        "f/documents/0/a = 1 @1:4 ?", "f/documents/1/b = 2 @3:4 ?", "f/documents/2/[0] = c @6:3 ?"
    }, Rows("a: 1\n---\nb: 2\n...\n---\n- c\n"));

    [Fact]
    public void Aliases_repeat_the_anchored_rows_at_the_anchor_position() => Assert.Equal(new[] {
        "f/documents/0/base/x = 1 @2:6 ?", "f/documents/0/base/y/[0] = 2 @3:7 ?",
        "f/documents/0/use/x = 1 @2:6 ?", "f/documents/0/use/y/[0] = 2 @3:7 ?",
        "f/documents/0/scalar = text @5:9 ?", "f/documents/0/again = text @5:9 ?"
    }, Rows("base: &b\n  x: 1\n  y: [2]\nuse: *b\nscalar: &s text\nagain: *s\n"));

    [Fact]
    public void Tags_are_reported_as_the_native_type() => Assert.Equal(new[] {
        "f/documents/0/a = 5 @3:4 tag:yaml.org,2002:int", "f/documents/0/b = text @4:4 !local",
        "f/documents/0/c = v @5:4 tag:example.com,2000:x", "f/documents/0/d = w @6:4 tag:example.com,2000:y"
    }, Rows("%TAG !e! tag:example.com,2000:\n---\na: !!int 5\nb: !local text\nc: !<tag:example.com,2000:x> v\nd: !e!y w\n"));

    [Theory]
    [InlineData("a: [1, 2\n")]
    [InlineData("a: *missing\n")]
    [InlineData("a: 1\na: 2\n")]
    public void Invalid_yaml_gives_one_failed_row(string yaml) => Assert.Equal(new[] { "f failed NativeParseFailed" }, Rows(yaml));

    [Theory]
    [InlineData("a: 1\n? [x, y]\n: v\n")]
    [InlineData("a: &k {b: 1}\nc: {*k : v}\n")]
    [InlineData("a: &k text\nb: &k [1]\nc: {*k : v}\n")]
    public void A_mapping_key_that_is_not_a_scalar_is_refused(string yaml)
    {
        var row = Assert.Single(UnifiedDocumentCodec.Document(yaml, "f", ".yml"));
        Assert.Equal("f failed NativeParseFailed", Describe(row));
        Assert.Equal("NotSupportedException: Native YAML has a mapping key that is not a scalar.", row["reason"]);
    }

    [Fact]
    public void An_alias_of_a_scalar_can_be_a_mapping_key() => Assert.Equal(new[] {
        "f/documents/0/a = text @1:4 ?", "f/documents/0/b/[0] = 1 @2:8 ?", "f/documents/0/c = name @3:4 ?", "f/documents/0/d/name = v @4:10 ?"
    }, Rows("a: &k text\nb: &k [1]\nc: &k name\nd: {*k : v}\n"));

    [Theory]
    [InlineData("? &a [*a]\n: v\n")]
    [InlineData("? &a {b: *a}\n: v\n")]
    [InlineData("a: &a [*a]\nb: {*a : v}\n")]
    [InlineData("a: {*k : v}\nb: &k text\n")]
    [InlineData("ScriptModules:\n  ? &a [*a]\n  : ScriptFile: Status.hmi.js\n")]
    public async Task Unsafe_alias_in_a_mapping_key_is_refused_without_ending_the_process(string yaml)
    {
        var document = await RunChild("document", yaml);
        Assert.True(document.ExitCode == 0, FixtureExit.Describe(document.ExitCode, Head(document.Stderr)));
        Assert.Contains(" failed ", document.Stdout);
        var pair = await RunChild("pair", yaml);
        Assert.True(pair.ExitCode == 0, FixtureExit.Describe(pair.ExitCode, Head(pair.Stderr)));
        Assert.StartsWith("refused ", pair.Stdout);
    }

    [Theory]
    [InlineData("&a [*a]\n")]
    [InlineData("&a {b: *a}\n")]
    [InlineData("a: &a [&b [*a, *b]]\n")]
    public async Task Self_reference_as_a_value_gives_a_cycle_row(string yaml)
    {
        var document = await RunChild("document", yaml);
        Assert.True(document.ExitCode == 0, FixtureExit.Describe(document.ExitCode, Head(document.Stderr)));
        Assert.Contains(" failed NativeCycleOrDepthLimit", document.Stdout);
    }

    [Fact]
    public async Task Yaml_nested_beyond_the_parser_limit_is_refused_without_ending_the_process()
    {
        const int depth = 20_000;
        string yaml = new string('[', depth) + new string(']', depth);
        var document = await RunChild("document", yaml);
        Assert.True(document.ExitCode == 0, FixtureExit.Describe(document.ExitCode, Head(document.Stderr)));
        Assert.Equal("f failed NativeParseFailed", document.Stdout.Trim());
        var pair = await RunChild("pair", yaml);
        Assert.True(pair.ExitCode == 0, FixtureExit.Describe(pair.ExitCode, Head(pair.Stderr)));
        Assert.StartsWith("refused ", pair.Stdout);
    }

    private static string Chain(string first, string second, int repeats) => "- &" + first + " [x]\n"
        + string.Concat(Enumerable.Repeat("- &" + second + " [*" + first + "]\n- &" + first + " [*" + second + "]\n", repeats));

    // Two equal deep keys, and one key of 2^30 leaves: reading them must not compare or hash the key content.
    public static TheoryData<string, string> CostlyKeys() => new() {
        { "equal chains", Chain("a", "b", 20_000) + Chain("c", "d", 20_000) + "- {? *a : v, ? *c : w}\n" },
        { "doubled levels", "- &a0 [x, x]\n" + string.Concat(Enumerable.Range(1, 30).Select(i => $"- &a{i} [*a{i - 1}, *a{i - 1}]\n")) + "- {? *a30 : v}\n" }
    };

    [Theory, MemberData(nameof(CostlyKeys))]
    public async Task Costly_mapping_key_is_refused_before_loading(string name, string yaml)
    {
        Assert.NotEmpty(name);
        var document = await RunChild("document", yaml);
        Assert.True(document.ExitCode == 0, FixtureExit.Describe(document.ExitCode, Head(document.Stderr)));
        Assert.Equal("f failed NativeParseFailed", document.Stdout.Trim());
        var pair = await RunChild("pair", yaml);
        Assert.True(pair.ExitCode == 0, FixtureExit.Describe(pair.ExitCode, Head(pair.Stderr)));
        Assert.StartsWith("refused NotSupportedException: Native YAML has a mapping key", pair.Stdout);
    }

    // Hashing the ancestors needs minutes here; the child's 60 s timeout bounds the test, a normal run takes about a second.
    [Fact]
    public async Task Long_alias_chain_as_a_value_is_read_without_hashing_the_chain()
    {
        string yaml = Chain("a", "b", 2_000);
        var document = await RunChild("document", yaml);
        Assert.True(document.ExitCode == 0, FixtureExit.Describe(document.ExitCode, Head(document.Stderr)));
        Assert.Contains(" failed NativeCycleOrDepthLimit", document.Stdout);
        var pair = await RunChild("pair", yaml);
        Assert.StartsWith("refused NotSupportedException: Only a single exact module", pair.Stdout);
    }

    // The runtime writes the whole recursion to stderr; its first lines name the cause.
    private static string Head(string text) => text.Length <= 600 ? text : text.Substring(0, 600);

    private static async Task<TiaMcp.Shared.LocalProcessResult> RunChild(string entry, string yaml)
    {
        string directory = Path.Combine(Path.GetTempPath(), "unified-yaml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Status.hmi.yml"), yaml);
            File.WriteAllText(Path.Combine(directory, "Status.hmi.js"), "export const x = 1;\n");
            var result = await TiaMcp.Shared.LocalProcess.Run(
                Path.Combine(AppContext.BaseDirectory, "unified-yaml-net48", "TiaMcp.UnifiedYaml.Fixture.exe"),
                new[] { entry, directory }, Path.GetTempPath(), null, 60);
            Assert.False(result.TimedOut);
            return result;
        }
        finally { Directory.Delete(directory, true); }
    }
}
