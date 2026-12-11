using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace TiaMcp.ReleaseTool;

internal sealed record ApprovalRename(string From, string To);
internal sealed record CheckChangeRename(string Task, string MaintainerDate, string Reason, string From, string To);

// Rewrites before-side tokens with approved renames so an assertion that changed only by a verified rename still matches.
// Longest entries apply first and each token or string region is rewritten at most once.
internal sealed class RenameMap
{
    private sealed record Entry(string From, string[] Segments, string To, bool Path);

    private static readonly HashSet<SyntaxKind> StringKinds =
    [
        SyntaxKind.StringLiteralToken, SyntaxKind.InterpolatedStringTextToken, SyntaxKind.SingleLineRawStringLiteralToken,
        SyntaxKind.MultiLineRawStringLiteralToken, SyntaxKind.Utf8StringLiteralToken, SyntaxKind.Utf8SingleLineRawStringLiteralToken,
        SyntaxKind.Utf8MultiLineRawStringLiteralToken
    ];

    private readonly Entry[] entries;

    internal static readonly RenameMap Empty = new([]);

    internal RenameMap(IEnumerable<ApprovalRename> renames) => entries = renames
        .Select(rename => new Entry(rename.From, rename.From.Split('.'), rename.To, rename.From.Contains('/')))
        .OrderByDescending(entry => entry.From.Length).ThenBy(entry => entry.From, StringComparer.Ordinal).ToArray();

    internal bool IsEmpty => entries.Length == 0;

    // Same shape as CheckLoosening.Tokens: token texts joined by single spaces.
    internal string Tokens(SyntaxNode node)
    {
        if (IsEmpty) return CheckLoosening.Tokens(node);
        var tokens = node.DescendantTokens().ToArray();
        var output = new List<string>(tokens.Length);
        for (int index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            if (token.IsKind(SyntaxKind.IdentifierToken))
            {
                var run = new List<string> { token.Text };
                while (index + 2 < tokens.Length && tokens[index + 1].IsKind(SyntaxKind.DotToken) &&
                    tokens[index + 2].IsKind(SyntaxKind.IdentifierToken))
                {
                    run.Add(tokens[index + 2].Text);
                    index += 2;
                }
                output.Add(string.Join(" . ", Names(run)));
            }
            else output.Add(StringKinds.Contains(token.Kind()) ? Text(token.Text) : token.Text);
        }
        return string.Join(" ", output);
    }

    // A dotted run is rewritten where an entry's segments occur as a contiguous run of not yet rewritten segments.
    private IEnumerable<string> Names(List<string> run)
    {
        var parts = run.Select(segment => (Text: segment, Done: false)).ToList();
        foreach (var entry in entries.Where(entry => !entry.Path))
            for (int start = 0; start + entry.Segments.Length <= parts.Count; start++)
            {
                bool match = true;
                for (int offset = 0; offset < entry.Segments.Length && match; offset++)
                    match = !parts[start + offset].Done && parts[start + offset].Text == entry.Segments[offset];
                if (!match) continue;
                parts.RemoveRange(start, entry.Segments.Length);
                parts.Insert(start, (string.Join(" . ", entry.To.Split('.')), true));
            }
        return parts.Select(part => part.Text);
    }

    private static bool Boundary(string text, int index) =>
        index < 0 || index >= text.Length || text[index] is '/' or '\\' or '.' or '"' || char.IsWhiteSpace(text[index]);

    // Inside string literals only path and dotted-name entries apply, at path, namespace, quote or whitespace boundaries.
    private string Text(string text)
    {
        var claimed = new List<(int Start, int Length, string To)>();
        foreach (var entry in entries.Where(entry => entry.Path || entry.Segments.Length > 1))
            for (int start = text.IndexOf(entry.From, StringComparison.Ordinal); start >= 0;
                start = text.IndexOf(entry.From, start + 1, StringComparison.Ordinal))
            {
                int end = start + entry.From.Length;
                if (!Boundary(text, start - 1) || !Boundary(text, end) ||
                    claimed.Any(region => start < region.Start + region.Length && region.Start < end)) continue;
                claimed.Add((start, entry.From.Length, entry.To));
            }
        if (claimed.Count == 0) return text;
        var builder = new StringBuilder(text.Length);
        int position = 0;
        foreach (var region in claimed.OrderBy(region => region.Start))
        {
            builder.Append(text, position, region.Start - position).Append(region.To);
            position = region.Start + region.Length;
        }
        return builder.Append(text, position, text.Length - position).ToString();
    }
}

internal static class CheckRenames
{
    private static readonly Regex Name = new(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant);

    // Receivers the loosening scanner treats as assertion calls.
    private static readonly HashSet<string> AssertionReceivers = new(StringComparer.Ordinal) { "Assert", "CollectionAssert", "StringAssert" };

    // Assertion receivers, helpers, data attributes and xUnit Assert members; a rename may never rewrite them.
    // Members invoked on an assertion receiver at the merge base or HEAD are rejected as well (see Verify).
    private static readonly HashSet<string> AssertionNames = new(StringComparer.Ordinal)
    {
        "Assert", "CollectionAssert", "StringAssert", "Contains", "Excludes", "Check", "check", "require", "assert",
        "InlineData", "MemberData", "TheoryData", "Fact", "Theory", "Skip", "SkipUnless", "SkipWhen", "Timeout",
        "All", "AllAsync", "Collection", "CollectionAsync", "DoesNotContain", "DoesNotMatch", "Empty", "EndsWith", "Equal", "Equivalent",
        "EquivalentWithExclusions", "Fail", "False", "InRange", "IsAssignableFrom", "IsNotAssignableFrom", "IsNotType", "IsType",
        "Matches", "Multiple", "NotEmpty", "NotEqual", "NotInRange", "NotNull", "NotSame", "NotStrictEqual", "Null", "ProperSubset",
        "ProperSuperset", "PropertyChanged", "PropertyChangedAsync", "Raises", "RaisesAny", "RaisesAnyAsync", "RaisesAsync", "Same",
        "Single", "StartsWith", "StrictEqual", "Subset", "Superset", "Throws", "ThrowsAny", "ThrowsAnyAsync", "ThrowsAsync", "True",
        "Distinct", "NotContains"
    };

    internal static ApprovalRename[] Read(string value)
    {
        string text = value.TrimStart().StartsWith('[') ? value : File.ReadAllText(value);
        var renames = System.Text.Json.JsonSerializer.Deserialize<ApprovalRename[]>(text, CheckChangeApprovals.Json);
        if (renames == null || renames.Any(rename => rename == null))
            throw new ReleaseException("-Renames requires a JSON array of {\"from\": \"...\", \"to\": \"...\"} entries", 64);
        return renames;
    }

    // Keeps only renames proven by the history between the merge base and HEAD; every rejected entry is reported.
    // The scan reads the working tree, so renames are refused while any tracked or untracked .cs file differs from HEAD.
    internal static CheckChangeRename[] Verify(IEnumerable<CheckChangeRename> requested, string common,
        Func<string[], CommandResult> git, TextWriter rejections)
    {
        var rows = requested.Distinct().ToArray();
        var targets = rows.GroupBy(row => row.From ?? "", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(row => row.To).Distinct(StringComparer.Ordinal).Count(),
                StringComparer.Ordinal);
        var identifiers = new Dictionary<(string Revision, string Name), bool>();
        var assertionMembers = new Dictionary<(string Revision, string Name), bool>();
        bool? dirty = null;
        var trees = new Dictionary<string, string[]>();
        string[]? moves = null;
        string Run(params string[] args)
        {
            var result = git(args);
            ProcessRunner.RequireSuccess(result, "Rename verification");
            return result.StandardOutput;
        }
        // True when a .cs file at the revision that contains the text has a syntax node passing the test.
        bool Search(string revision, string text, bool word, Func<SyntaxNode, bool> test)
        {
            var grep = git(["grep", "-l", "-z", .. word ? new[] { "-w" } : [], "-F", "-e", text, revision, "--", "*.cs"]);
            if (grep.ExitCode != 1) ProcessRunner.RequireSuccess(grep, "Rename verification");
            return grep.ExitCode == 0 && grep.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => entry.StartsWith(revision + ":", StringComparison.Ordinal) ? entry[(revision.Length + 1)..] : entry)
                .Any(path => test(CSharpSyntaxTree.ParseText(Run("show", revision + ":" + path)).GetRoot()));
        }
        bool Identifier(string revision, string name)
        {
            if (identifiers.TryGetValue((revision, name), out bool known)) return known;
            return identifiers[(revision, name)] = Search(revision, name, true, root => root.DescendantTokens()
                .Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name));
        }
        bool AssertionMember(string revision, string name)
        {
            if (assertionMembers.TryGetValue((revision, name), out bool known)) return known;
            return assertionMembers[(revision, name)] = Search(revision, "Assert." + name, false, root => root.DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
                .Any(call => call.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax access &&
                    access.Name.Identifier.ValueText == name && AssertionReceivers.Contains(access.Expression.ToString().Split('.')[^1])));
        }
        bool Dirty() => dirty ??= Run("status", "--porcelain=v1", "-z", "--untracked-files=all", "--", "*.cs").Length > 0;
        bool Under(string path, string prefix) => path == prefix.TrimEnd('/') ||
            path.StartsWith(prefix.TrimEnd('/') + "/", StringComparison.Ordinal);
        bool PathAt(string revision, string prefix)
        {
            if (!trees.TryGetValue(revision, out var paths))
                trees[revision] = paths = Run("ls-tree", "-r", "--name-only", "-z", revision).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return paths.Any(path => Under(path, prefix));
        }
        bool Moved(string from, string to)
        {
            if (moves == null)
            {
                var parts = Run("diff", "-M", "--name-status", "-z", common, "HEAD").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var renamed = new List<string>();
                for (int index = 0; index < parts.Length;)
                {
                    string status = parts[index++];
                    if (status.StartsWith('R') || status.StartsWith('C'))
                    {
                        if (status.StartsWith('R')) renamed.Add(parts[index] + "\0" + parts[index + 1]);
                        index += 2;
                    }
                    else index++;
                }
                moves = renamed.ToArray();
            }
            return moves.Select(move => move.Split('\0')).Any(move => Under(move[0], from) && Under(move[1], to));
        }
        string? Problem(CheckChangeRename row)
        {
            if (string.IsNullOrWhiteSpace(row.From) || string.IsNullOrWhiteSpace(row.To)) return "empty name";
            if (row.From == row.To) return "from equals to";
            if (targets[row.From] > 1) return "duplicate from with different targets";
            var segments = Regex.Split(row.From + " " + row.To, "[^A-Za-z0-9_]+").Where(part => part.Length > 0).Distinct().ToArray();
            if (segments.Any(AssertionNames.Contains)) return "names an assertion API";
            bool path = row.From.Contains('/');
            if (!path && (!Name.IsMatch(row.From) || !Name.IsMatch(row.To))) return "neither an identifier, a dotted name nor a path";
            if (Dirty()) return ".cs files differ from HEAD; commit them before renames apply";
            if (segments.Any(segment => AssertionMember(common, segment) || AssertionMember("HEAD", segment)))
                return "names a member invoked on an assertion receiver";
            if (path)
            {
                if (!PathAt(common, row.From)) return "no path under from at the merge base";
                if (PathAt("HEAD", row.From)) return "a path under from still exists at HEAD";
                if (PathAt(common, row.To)) return "a path under to already existed at the merge base";
                return Moved(row.From, row.To) ? null : "git diff -M shows no rename from under from to under to";
            }
            string fromName = row.From.Split('.')[^1], toName = row.To.Split('.')[^1];
            if (!Identifier(common, fromName)) return fromName + " is not an identifier at the merge base";
            if (Identifier("HEAD", fromName)) return fromName + " is still an identifier at HEAD";
            if (Identifier(common, toName)) return toName + " was already an identifier at the merge base";
            return Identifier("HEAD", toName) ? null : toName + " is not an identifier at HEAD";
        }
        var accepted = new List<CheckChangeRename>();
        foreach (var row in rows)
        {
            if (Problem(row) is { } problem)
                rejections.WriteLine($"Rename rejected ({row.Task}): {row.From} -> {row.To}: {problem}");
            else accepted.Add(row);
        }
        return accepted.ToArray();
    }

    internal static RenameMap Map(IEnumerable<CheckChangeRename> renames) =>
        new(renames.Select(row => new ApprovalRename(row.From, row.To)).Distinct());
}
