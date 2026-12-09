using TiaMcp.ReleaseTool;
using Xunit;

namespace TiaMcp.ReleaseTool.Tests;

// ARCH-3C-2 moved the approval ledger with the release tool. The audit reads older revisions at the old path and accepts
// only a byte-identical move; every other change to the ledger still needs an approval-only maintainer commit.
public sealed class ApprovalLedgerMoveTests
{
    private const string Empty = """{"format":2,"tasks":[]}""";

    private static string Ledger(StaticTree tree, params string[] tests)
    {
        tree.Write(CheckChangeApprovals.RelativePath, Empty);
        foreach (var test in tests)
            CheckChangeApprovals.Record(tree.Root, "TASK-" + test, "2026-12-08", "decision",
                [new("tests/" + test + ".cs", "test-removed", test, "removed")], null);
        return File.ReadAllText(Path.Combine(tree.Root, CheckChangeApprovals.RelativePath));
    }

    // "base" and "move^" hold the ledger only at the old path; "move" and HEAD hold it only at the new path.
    private static Func<string[], CommandResult> Git(string original, string moved, bool moveInRange = true) => args =>
    {
        string? Show(string spec)
        {
            int colon = spec.IndexOf(':');
            string revision = spec[..colon], path = spec[(colon + 1)..];
            bool old = revision is "base" or "move^";
            if (path == CheckChangeApprovals.LegacyRelativePath) return old ? original : null;
            if (path == CheckChangeApprovals.RelativePath) return old ? null : moved;
            return null;
        }
        return args[0] switch
        {
            "merge-base" => new(0, "base", ""),
            "rev-list" => new(0, moveInRange ? "move" : "", ""),
            "diff-tree" => new(0, CheckChangeApprovals.LegacyRelativePath + "\n" + CheckChangeApprovals.RelativePath + "\neng/release/Program.cs", ""),
            "show" when args.Contains("--format=%s") => new(0, "Move the release tool to eng/release", ""),
            "show" => Show(args[1]) is { } text ? new(0, text, "") : new(128, "", "fatal: path does not exist"),
            _ => new(0, "", "")
        };
    };

    [Fact]
    public void A_byte_identical_move_from_the_old_folder_is_not_a_violation()
    {
        using var tree = new StaticTree();
        string ledger = Ledger(tree, "A", "B");
        var audit = CheckChangeApprovals.Audit(tree.Root, "base", [], Git(ledger, ledger));
        Assert.Empty(audit.Added);
        Assert.Empty(audit.Unauthorized);
        Assert.Empty(audit.Violations!);
    }

    [Fact]
    public void A_move_that_also_adds_an_approval_is_a_violation_and_the_approval_stays_unauthorized()
    {
        using var tree = new StaticTree();
        string original = Ledger(tree, "A");
        string moved = Ledger(tree, "A", "B");
        var audit = CheckChangeApprovals.Audit(tree.Root, "base", [], Git(original, moved));
        Assert.Equal("tests/B.cs", Assert.Single(audit.Added).Path);
        Assert.Single(audit.Unauthorized);
        Assert.Equal("commit:move", Assert.Single(audit.Violations!).Identifier);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData(" ")]
    public void A_move_that_only_reformats_the_ledger_is_a_violation(string suffix)
    {
        using var tree = new StaticTree();
        string original = Ledger(tree, "A");
        tree.Write(CheckChangeApprovals.RelativePath, original + suffix);
        var audit = CheckChangeApprovals.Audit(tree.Root, "base", [], Git(original, original + suffix));
        Assert.Empty(audit.Added);
        Assert.Equal("commit:move", Assert.Single(audit.Violations!).Identifier);
    }

    [Fact]
    public void A_base_with_the_ledger_only_at_the_old_path_keeps_its_history()
    {
        using var tree = new StaticTree();
        string ledger = Ledger(tree, "A", "B", "C");
        var audit = CheckChangeApprovals.Audit(tree.Root, "base", [], Git(ledger, ledger, moveInRange: false));
        Assert.Empty(audit.Added);
        Assert.Empty(audit.Unauthorized);
        Assert.Empty(audit.Violations!);
    }
}
