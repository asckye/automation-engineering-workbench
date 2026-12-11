using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TiaMcp.ReleaseTool;

internal sealed record ReviewFinding(string Path, string Kind, string Identifier, string Message, int Line = 0);
internal sealed record CheckChangeApproval(string Path, string Kind, string Identifier, string MaintainerDate, string Reason, string Task = "");
internal sealed record ApprovalItem(string Path, string Kind, string Identifier);
internal sealed record ApprovalTask(string Task, string MaintainerDate, string Reason, ApprovalItem[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ApprovalRename[]? Renames = null);
internal sealed record ApprovalLedger(CheckChangeApproval[] Items, CheckChangeRename[] Renames);
// Renames lists the rename entries introduced by approval-only maintainer commits since the merge base (still unverified);
// UnauthorizedRenames lists entries added since the merge base in any other way.
internal sealed record ApprovalAudit(CheckChangeApproval[] Added, CheckChangeApproval[] Unauthorized, ReviewFinding[]? Violations = null,
    CheckChangeRename[]? Renames = null, CheckChangeRename[]? UnauthorizedRenames = null);

internal static class CheckChangeApprovals
{
    internal const string RelativePath = "eng/release/baselines/approved-check-changes.json";
    // Where the ledger lived before the release tool moved to eng/release (ARCH-3C-2); read only for older revisions.
    internal const string LegacyRelativePath = "build-tools/release/baselines/approved-check-changes.json";
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private sealed record Document(int Format, ApprovalTask[] Tasks);

    internal static CheckChangeApproval[] Load(string root) => LoadLedger(root).Items;

    internal static ApprovalLedger LoadLedger(string root) => File.Exists(Path.Combine(root, RelativePath))
        ? Parse(File.ReadAllText(Path.Combine(root, RelativePath))) : new([], []);

    private static Document Read(string text)
    {
        var document = JsonSerializer.Deserialize<Document>(text, Json);
        if (document is not { Format: 2, Tasks: not null } || document.Tasks.Any(task =>
            task == null || string.IsNullOrWhiteSpace(task.Task) || task.Items == null || task.Renames?.Any(rename => rename == null) == true))
            throw new ReleaseException("Approvals require format 2 with task groups");
        return document;
    }

    internal static ApprovalLedger Parse(string text)
    {
        var document = Read(text);
        var rows = document.Tasks.SelectMany(task => task.Items.Select(item =>
            new CheckChangeApproval(item.Path, item.Kind, item.Identifier, task.MaintainerDate, task.Reason, task.Task))).ToArray();
        foreach (var row in rows)
            if (row == null || string.IsNullOrWhiteSpace(row.Path) || row.Path.Contains('\\') || row.Path.StartsWith('/') ||
                row.Path.Split('/').Any(part => part is ".." or "." or "") || row.Path.Contains(':') ||
                string.IsNullOrWhiteSpace(row.Kind) || string.IsNullOrWhiteSpace(row.Identifier) || string.IsNullOrWhiteSpace(row.Reason) ||
                !DateOnly.TryParseExact(row.MaintainerDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new ReleaseException("Approval requires an exact path, kind, identifier, maintainer date and reason");
        if (rows.DistinctBy(row => (row.Path, row.Kind, row.Identifier)).Count() != rows.Length)
            throw new ReleaseException("Duplicate check-change approval");
        var renames = document.Tasks.SelectMany(task => (task.Renames ?? []).Select(rename =>
            new CheckChangeRename(task.Task, task.MaintainerDate, task.Reason, rename.From, rename.To))).ToArray();
        if (renames.Any(row => string.IsNullOrWhiteSpace(row.Reason) ||
            !DateOnly.TryParseExact(row.MaintainerDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            throw new ReleaseException("Approval renames require a maintainer date and reason");
        return new(rows, renames);
    }

    internal static bool IsLeadCommit(string subject, string[] paths) =>
        subject.StartsWith("Record maintainer approval", StringComparison.Ordinal) &&
        paths.Length == 1 && paths[0] == RelativePath;

    internal static ApprovalAudit Audit(string root, string basis, IReadOnlyList<CheckChange> changes,
        Func<string[], CommandResult>? run = null)
    {
        run ??= args => ReviewChangeSet.Git("git", args, root);
        string Git(params string[] args)
        {
            var result = run(args);
            ProcessRunner.RequireSuccess(result, "Approval provenance");
            return result.StandardOutput.Trim();
        }
        string? Text(string revision, string path)
        {
            var result = run(["show", revision + ":" + path]);
            return result.ExitCode == 0 ? result.StandardOutput : null;
        }
        string? Ledger(string revision) => Text(revision, RelativePath) ?? Text(revision, LegacyRelativePath);
        ApprovalLedger At(string revision) => Ledger(revision) is { } text ? Parse(text) : new([], []);
        // A commit that only moves the ledger from the old folder, byte for byte, changes no approval.
        bool PureMove(string commit) => Text(commit + "^", RelativePath) == null && Text(commit, RelativePath) is { } moved
            && Text(commit + "^", LegacyRelativePath) is { } original && string.Equals(moved, original, StringComparison.Ordinal);
        string common = Git("merge-base", basis, "HEAD");
        var current = LoadLedger(root);
        var original = At(common);
        var added = current.Items.Except(original.Items).ToArray();
        var authorized = new HashSet<CheckChangeApproval>();
        var renames = new HashSet<CheckChangeRename>();
        var violations = new List<ReviewFinding>();
        foreach (var commit in Git("rev-list", "--reverse", common + "..HEAD", "--", RelativePath).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var ledger = At(commit);
            var previous = At(commit + "^");
            var paths = Git("diff-tree", "--no-commit-id", "--name-only", "-r", commit).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (IsLeadCommit(Git("show", "-s", "--format=%s", commit), paths))
            {
                authorized.UnionWith(ledger.Items.Except(previous.Items));
                renames.UnionWith(ledger.Renames.Except(previous.Renames));
            }
            else if (!PureMove(commit)) violations.Add(new(RelativePath, "approval-change-unauthorized", "commit:" + commit,
                "Approval file changed outside an approval-only maintainer commit"));
            authorized.IntersectWith(ledger.Items);
            renames.IntersectWith(ledger.Renames);
        }
        renames.IntersectWith(current.Renames);
        var head = run(["show", "HEAD:" + RelativePath]);
        string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
        string? working = File.Exists(Path.Combine(root, RelativePath)) ? File.ReadAllText(Path.Combine(root, RelativePath)) : null;
        if (head.ExitCode == 0 ? working == null || Normalize(head.StandardOutput) != Normalize(working) : working != null)
            violations.Add(new(RelativePath, "approval-change-unauthorized", "working-tree",
                "Approval file has uncommitted changes"));
        return new(added, added.Where(row => !authorized.Contains(row)).ToArray(), violations.ToArray(), renames.ToArray(),
            current.Renames.Except(original.Renames).Except(renames).ToArray());
    }

    internal static void Record(string root, string task, string date, string reason, IEnumerable<ReviewFinding> findings, string? output,
        IEnumerable<CheckChangeApproval>? unauthorized = null, IEnumerable<ApprovalRename>? renames = null,
        IEnumerable<CheckChangeRename>? unauthorizedRenames = null)
    {
        if (string.IsNullOrWhiteSpace(task)) throw new ReleaseException("-RecordApprovals requires -Task", 64);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ReleaseException("-RecordApprovals requires -Reason naming the task spec or maintainer decision", 64);
        var current = findings.ToArray();
        string? existing = File.Exists(Path.Combine(root, RelativePath)) ? File.ReadAllText(Path.Combine(root, RelativePath)) : null;
        var ledger = existing == null ? new([], []) : Parse(existing);
        var old = ledger.Items.Except(unauthorized ?? []).ToArray();
        var keys = current.Select(row => (row.Path, row.Kind, row.Identifier)).ToHashSet();
        var requested = (unauthorized ?? []).Concat(output != null && File.Exists(output) ? Parse(File.ReadAllText(output)).Items.Except(old) : []);
        if (requested.Any(row => !keys.Contains((row.Path, row.Kind, row.Identifier))))
            throw new ReleaseException("Approval does not match a finding in the current diff", 64);
        var rows = Unapproved(current, old).Select(row => new CheckChangeApproval(row.Path, row.Kind, row.Identifier, date, reason, task)).ToArray();
        // Rename lists stay with their task record, including records that hold only renames. Renames added outside an
        // approval-only commit (for example an earlier uncommitted draft) stay only when they were supplied and verified again.
        var maps = ledger.Renames.Except(unauthorizedRenames ?? [])
            .Concat((renames ?? []).Select(rename => new CheckChangeRename(task, date, reason, rename.From, rename.To)))
            .Distinct().ToLookup(row => (row.Task, row.MaintainerDate, row.Reason));
        var order = (existing == null ? [] : Read(existing).Tasks.Select(group => (group.Task, group.MaintainerDate, group.Reason)))
            .Concat(old.Concat(rows).Select(row => (row.Task, row.MaintainerDate, row.Reason))).Concat(maps.Select(group => group.Key))
            .Distinct();
        var items = old.Concat(rows).ToLookup(row => (row.Task, row.MaintainerDate, row.Reason));
        var groups = order.Where(key => items[key].Any() || maps[key].Any())
            .Select(key => new ApprovalTask(key.Task, key.MaintainerDate, key.Reason,
                items[key].Select(row => new ApprovalItem(row.Path, row.Kind, row.Identifier)).ToArray(),
                maps[key].Any() ? maps[key].Select(row => new ApprovalRename(row.From, row.To)).ToArray() : null)).ToArray();
        string text = JsonSerializer.Serialize(new Document(2, groups), Json) + "\n";
        Parse(text);
        File.WriteAllText(output ?? Path.Combine(root, RelativePath), text);
    }

    internal static ReviewFinding[] Unapproved(IEnumerable<ReviewFinding> findings, IEnumerable<CheckChangeApproval> approvals)
    {
        var keys = approvals.Select(row => (row.Path, row.Kind, row.Identifier)).ToHashSet();
        return findings.Where(row => !keys.Contains((row.Path, row.Kind, row.Identifier))).ToArray();
    }
}
