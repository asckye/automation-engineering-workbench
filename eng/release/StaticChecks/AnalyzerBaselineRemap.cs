using System.Text.Json;
using System.Text.RegularExpressions;

namespace TiaMcp.ReleaseTool;

// One rename row of a -Remap map. Paths are repository path prefixes; names are dotted namespace or type prefixes, optionally
// limited to baseline entries whose (mapped) path lies under Path. A name row whose To equals From keeps that name (and what follows
// it) inside a renamed prefix, e.g. a type that stays in its historical namespace.
internal sealed record AnalyzerRemapRule(string From, string To, string? Path = null);
internal sealed record AnalyzerRemapMap(AnalyzerRemapRule[]? Paths, AnalyzerRemapRule[]? Names);

internal static partial class AnalyzerWarnings
{
    private static readonly Regex DottedName = new(@"\A[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*\z", RegexOptions.CultureInvariant);

    internal static string Fingerprint(string rule, string path, string member, string anchor, string message) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new[] { rule, path, member, anchor, message })))).ToLowerInvariant();

    internal static AnalyzerRemapMap ReadRemap(string path)
    {
        var map = JsonSerializer.Deserialize<AnalyzerRemapMap>(File.ReadAllText(path), Json)
            ?? throw new ReleaseException("Invalid analyzer remap map: " + path, 64);
        var paths = map.Paths ?? [];
        var names = map.Names ?? [];
        if (paths.Length + names.Length == 0) throw new ReleaseException("Analyzer remap map has no rows: " + path, 64);
        foreach (var row in paths)
            if (row is not { From.Length: > 0, To.Length: > 0, Path: null } || row.From == row.To ||
                row.From.Contains('\\') || row.To.Contains('\\') || row.From.StartsWith('/') || row.To.StartsWith('/'))
                throw new ReleaseException("Invalid analyzer remap path row: " + row?.From + " -> " + row?.To, 64);
        foreach (var row in names)
            if (row is not { From.Length: > 0, To.Length: > 0 } || !DottedName.IsMatch(row.From) ||
                !DottedName.IsMatch(row.To) || row.Path is { Length: 0 })
                throw new ReleaseException("Invalid analyzer remap name row: " + row?.From + " -> " + row?.To, 64);
        if (paths.GroupBy(row => row.From).Any(group => group.Count() > 1) || names.GroupBy(row => (row.From, row.Path)).Any(group => group.Count() > 1))
            throw new ReleaseException("Analyzer remap map repeats a row: " + path, 64);
        return map with { Paths = paths, Names = names };
    }

    // A prefix matches a whole path or ends at a '/' boundary (src/Logic covers src/Logic/A.cs, never src/LogicX/A.cs).
    private static bool Under(string path, string prefix) =>
        path == prefix || path.StartsWith(prefix.EndsWith('/') ? prefix : prefix + "/", StringComparison.Ordinal);

    // Longest matching prefix.
    internal static string RemapPath(AnalyzerRemapMap map, string path)
    {
        var row = map.Paths!.Where(row => Under(path, row.From)).MaxBy(row => row.From.Length);
        return row == null ? path : row.To + path[row.From.Length..];
    }

    // Dotted names in member, anchor and message text. Member and anchor are token texts joined by spaces ("A . B"), messages
    // use plain dots (tokens: false). The longest applicable prefix wins, a row limited to a path prefix wins over an unlimited
    // row with the same From.
    internal static string RemapNames(AnalyzerRemapMap map, string path, string text, bool tokens)
    {
        var rows = map.Names!.Where(row => row.Path == null || Under(path, row.Path))
            .GroupBy(row => row.From).Select(group => group.OrderBy(row => row.Path == null ? 1 : 0).ThenByDescending(row => row.Path?.Length ?? 0).First())
            .OrderByDescending(row => row.From.Length).ToArray();
        if (rows.Length == 0) return text;
        var pattern = @"(?<![\w.])(?:" + string.Join("|", rows.Select((row, index) => "(?<r" + index + ">" +
            string.Join(@"\s*\.\s*", row.From.Split('.').Select(Regex.Escape)) + ")")) + @")(?!\w)";
        return Regex.Replace(text, pattern, match =>
        {
            var row = rows[Enumerable.Range(0, rows.Length).First(index => match.Groups["r" + index].Success)];
            return tokens ? string.Join(" . ", row.To.Split('.')) : row.To;
        }, RegexOptions.CultureInvariant);
    }

    private static string RemapContext(AnalyzerRemapMap map, string context)
    {
        var parts = context.Split('|');
        if (parts.Length != 4) throw new ReleaseException("Invalid analyzer baseline context: " + context);
        parts[1] = RemapPath(map, parts[1]);
        return string.Join("|", parts);
    }

    // Each baseline entry is mapped and must then equal exactly one observed warning (rule, path, member, anchor and message);
    // entries that share a mapped identity must come from one original identity and match as many observed warnings. An entry
    // whose source the reports did not compile is kept byte for byte when the map leaves it unchanged and refused otherwise.
    internal static (AnalyzerWarning[] Entries, List<string> Changes, List<string> Errors) Remap(AnalyzerRemapMap map, AnalyzerWarning[] baseline,
        AnalyzerWarningCollection current)
    {
        var errors = new List<string>();
        var changes = new List<string>();
        foreach (var entry in baseline.Where(entry => entry.Contexts is not { Length: > 0 }))
            errors.Add($"NO-CONTEXT {entry.Rule} {entry.Path}:{entry.Line}: a reviewed entry needs its compilation contexts");
        var mapped = baseline.Where(entry => entry.Contexts is { Length: > 0 }).Select(entry =>
        {
            if (Fingerprint(entry.Rule, entry.Path, entry.Member, entry.Anchor, entry.Message) != entry.Fingerprint)
                errors.Add("Invalid analyzer baseline fingerprint: " + entry.Path + ":" + entry.Line);
            var path = RemapPath(map, entry.Path);
            var member = RemapNames(map, path, entry.Member, tokens: true);
            var anchor = RemapNames(map, path, entry.Anchor, tokens: true);
            var message = RemapNames(map, path, entry.Message, tokens: false);
            return (Old: entry, New: entry with { Path = path, Member = member, Anchor = anchor, Message = message,
                Fingerprint = Fingerprint(entry.Rule, path, member, anchor, message),
                Contexts = entry.Contexts!.Select(context => RemapContext(map, context)).ToArray() });
        }).ToArray();
        var result = new List<AnalyzerWarning>();
        bool Observable((AnalyzerWarning Old, AnalyzerWarning New) pair) =>
            current.Sources.Contains(pair.New.Path) && ReleaseRules.Expected(current, pair.New);
        foreach (var pair in mapped.Where(pair => !Observable(pair)))
        {
            if (pair.New.Fingerprint == pair.Old.Fingerprint && pair.New.Contexts!.SequenceEqual(pair.Old.Contexts!)) result.Add(pair.Old);
            else errors.Add($"NOT-COMPILED {pair.Old.Rule} {pair.Old.Path}:{pair.Old.Line} -> {pair.New.Path}: the map changes an entry the reports " +
                "do not compile (source or security profile)");
        }
        mapped = mapped.Where(Observable).ToArray();
        var observed = current.Entries.GroupBy(entry => entry.Fingerprint).ToDictionary(group => group.Key,
            group => group.OrderBy(entry => entry.Line).ThenBy(entry => entry.Column).ToArray());
        foreach (var group in mapped.GroupBy(pair => pair.New.Fingerprint))
        {
            var first = group.First();
            if (group.Select(pair => pair.Old.Fingerprint).Distinct().Count() > 1)
            {
                errors.Add($"MERGE {first.New.Rule} {first.New.Path}: " + string.Join(", ", group.Select(pair => pair.Old.Path + ":" + pair.Old.Line)) +
                    " would become one identity");
                continue;
            }
            var matches = observed.GetValueOrDefault(group.Key) ?? [];
            if (matches.Length != group.Count())
            {
                errors.Add((matches.Length == 0 ? "UNMATCHED " : "AMBIGUOUS ") +
                    $"{first.Old.Rule} {first.Old.Path}:{first.Old.Line} -> {first.New.Path} [{first.New.Member}]: " +
                    $"{group.Count()} baseline entr{(group.Count() == 1 ? "y" : "ies")}, {matches.Length} observed warning(s)");
                continue;
            }
            foreach (var (pair, match) in group.OrderBy(pair => pair.Old.Line).ThenBy(pair => pair.Old.Column).Zip(matches))
            {
                var entry = pair.New with { Line = match.Line, Column = match.Column, EndLine = match.EndLine, EndColumn = match.EndColumn };
                if (entry != pair.Old)
                    changes.Add($"{entry.Rule} {pair.Old.Path}:{pair.Old.Line} -> {entry.Path}:{entry.Line} " +
                        (pair.Old.Fingerprint == entry.Fingerprint ? "(same identity)" : pair.Old.Fingerprint[..16] + " -> " + entry.Fingerprint[..16]));
                result.Add(entry);
            }
        }
        if (errors.Count == 0 && result.Count != baseline.Length)
            errors.Add($"Analyzer baseline entry count would change: {baseline.Length} -> {result.Count}");
        return (Order(result), changes, errors);
    }

    private static int RunRemap(string root, string baselinePath, AnalyzerWarningBaseline document, AnalyzerWarningCollection current, string mapPath)
    {
        var map = ReadRemap(LocalInputPath(root, mapPath));
        var (entries, changes, errors) = Remap(map, document.Entries, current);
        if (errors.Count != 0) return SourceCheck.Report("Analyzer baseline remap", errors, "Baseline not written.");
        File.WriteAllText(baselinePath, JsonSerializer.Serialize(new AnalyzerWarningBaseline(1, entries, document.InitializedRules), Json) + "\n");
        foreach (var change in changes) Console.WriteLine("REMAP " + change);
        return SourceCheck.Report("Analyzer baseline remap", [],
            $"{changes.Count} of {entries.Length} reviewed entries rewritten; every compiled entry matches exactly one observed warning.");
    }
}
