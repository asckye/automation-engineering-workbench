using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

[Trait("Category", "StaticChecks")]
public sealed class CheckRenameMapTests
{
    // True when the before-assertion over `before` matches the after-assertion over `after` under the map.
    private static bool Matches(string before, string after, params (string From, string To)[] renames) =>
        Scan($"[Fact] void T() {{ Assert.True({before}); }}", $"[Fact] void T() {{ Assert.True({after}); }}", renames).Count == 0;

    private static List<ReviewFinding> Scan(string before, string after, params (string From, string To)[] renames)
    {
        const string path = "tests/LayoutTests.cs";
        return CheckLoosening.Scan([new(path, path, "class LayoutTests {" + before + "}", "class LayoutTests {" + after + "}")], null,
            new RenameMap(renames.Select(rename => new ApprovalRename(rename.From, rename.To))));
    }

    [Theory]
    [InlineData("TiaMcp.Logic.X.Run()", "TiaMcp.Core.X.Run()", "TiaMcp.Logic", "TiaMcp.Core", true)]
    [InlineData("Logic.Run()", "Core.Run()", "TiaMcp.Logic", "TiaMcp.Core", false)]
    [InlineData("TiaMcp.Logic.Run()", "TiaMcp.Core.Run()", "Logic", "Core", true)]
    [InlineData("Check(\"TiaMcp.Logic.X\", \"Logic\")", "Check(\"TiaMcp.Core.X\", \"Logic\")", "TiaMcp.Logic", "TiaMcp.Core", true)]
    [InlineData("Check(\"Logic\")", "Check(\"Core\")", "TiaMcp.Logic", "TiaMcp.Core", false)]
    [InlineData("Check(\"EngineReply\")", "Check(\"HostWorkerReply\")", "EngineReply", "HostWorkerReply", false)]
    [InlineData("Check(\"src/Old/A.cs\")", "Check(\"src/New/A.cs\")", "src/Old", "src/New", true)]
    [InlineData("Check(\"src/Older/A.cs\")", "Check(\"src/Newer/A.cs\")", "src/Old", "src/New", false)]
    public void Identifier_dotted_and_path_entries_apply_at_their_boundaries(string before, string after, string from, string to, bool matches) =>
        Assert.Equal(matches, Matches(before, after, (from, to)));

    [Fact]
    public void Longer_entries_apply_first_and_nothing_is_rewritten_twice()
    {
        Assert.True(Matches("A.B", "B.C", ("A", "B"), ("B", "C")));
        Assert.False(Matches("A.B", "C.C", ("A", "B"), ("B", "C")));
        Assert.True(Matches("A.B", "Q.R", ("A.B", "Q.R"), ("B", "C")));
    }

    [Fact]
    public void A_rename_that_also_changes_a_value_is_still_a_finding()
    {
        const string before = "[Fact] void Count() { Assert.Equal(3, EngineReply.Count); }";
        Assert.Empty(Scan(before, before.Replace("EngineReply", "HostWorkerReply", StringComparison.Ordinal), ("EngineReply", "HostWorkerReply")));
        var finding = Assert.Single(Scan(before, "[Fact] void Count() { Assert.Equal(4, HostWorkerReply.Count); }",
            ("EngineReply", "HostWorkerReply")));
        Assert.Equal("assertion-removed", finding.Kind);
        Assert.Single(Scan(before, "[Fact] void Count() { Assert.True(HostWorkerReply.Count >= 3); }", ("EngineReply", "HostWorkerReply")));
    }

    [Fact]
    public void Data_rows_match_after_a_path_rename()
    {
        const string before = "[Theory][InlineData(\"src/Old/A.cs\")] void Exists(string path) { Assert.True(Check(path)); }";
        string after = before.Replace("src/Old/", "src/New/", StringComparison.Ordinal);
        Assert.Equal("assertion-removed", Assert.Single(Scan(before, after)).Kind);
        Assert.Empty(Scan(before, after, ("src/Old", "src/New")));
    }

    [Theory]
    [InlineData(" ", "Name", "empty name")]
    [InlineData("Name", "Name", "from equals to")]
    [InlineData("Assert", "Verify", "names an assertion API")]
    [InlineData("Limits.Check", "Limits.Probe", "names an assertion API")]
    [InlineData("Equal", "StrictEqual", "names an assertion API")]
    [InlineData("Subset", "ProperSubset", "names an assertion API")]
    [InlineData("Throws", "ThrowsAny", "names an assertion API")]
    [InlineData("Range.Low", "Range.InRange", "names an assertion API")]
    [InlineData("Old-Name", "NewName", "neither an identifier")]
    public void Malformed_entries_are_rejected_with_a_message(string from, string to, string message)
    {
        var output = new StringWriter();
        Assert.Empty(CheckRenames.Verify([new("T", "2026-12-11", "T.md", from, to)], "base",
            _ => throw new InvalidOperationException("git is not needed"), output));
        Assert.Contains(message, output.ToString());
    }

    [Fact]
    public void Several_names_mapped_onto_one_target_reject_every_entry()
    {
        var output = new StringWriter();
        Assert.Empty(CheckRenames.Verify([new("T", "2026-12-11", "T.md", "Mode.Strict", "Mode.Any"),
            new("U", "2026-12-11", "U.md", "Lenient", "Any"), new("V", "2026-12-11", "V.md", "src/A", "src/C/"),
            new("V", "2026-12-11", "V.md", "src/B", "src/C")], "base", _ => throw new InvalidOperationException("git is not needed"), output));
        Assert.Equal(4, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Count(line => line.Contains("several names map to the same target", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_duplicate_from_with_different_targets_rejects_every_entry()
    {
        var output = new StringWriter();
        Assert.Empty(CheckRenames.Verify([new("T", "2026-12-11", "T.md", "Old", "NewA"), new("U", "2026-12-11", "U.md", "Old", "NewB")],
            "base", _ => throw new InvalidOperationException("git is not needed"), output));
        Assert.Equal(2, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
