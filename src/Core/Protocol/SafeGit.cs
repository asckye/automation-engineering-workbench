using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TiaMcp.Shared;

namespace TiaMcp.Core.Protocol
{
    // One Git entry point for repositories that may come from outside (customer archives, VCI workspaces). The prefix
    // neutralises repository-local fsmonitor, hooks, signing and signature display (gpg.program), external diff and
    // textconv, and switches automatic maintenance and gc off, so a commit starts no background maintenance. Clean/process
    // filters, config-defined hooks (hook.<name>.command, not covered by core.hooksPath), gc hooks (gc.recentObjectsHook),
    // the commands Git LFS reads from the repository and partial-clone settings cannot be switched off per call, so a
    // repository that defines them in its own config is refused before any other Git command. A repository whose Git data
    // (.git file, commondir, config and its includes, alternates) names a network path is refused before Git reads it.
    // Every invocation also runs with GIT_NO_LAZY_FETCH=1, so a missing object is never fetched through a
    // repository-chosen transport command.
    public static class SafeGit
    {
        // Hooks point at an absolute directory that is never created: a relative value such as NUL resolves against the working
        // tree, where a repository could ship a folder of that name with hook scripts in it.
        private static readonly string NoHooks = Path.Combine(AppContext.BaseDirectory, "no-hooks-" + Guid.NewGuid().ToString("N"))
            .Replace('\\', '/');

        private static readonly string[] Prefix = { "--no-pager", "-c", "color.ui=false", "-c", "core.quotepath=false",
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=" + NoHooks, "-c", "commit.gpgsign=false",
            "-c", "log.showSignature=false", "-c", "safe.bareRepository=explicit", "-c", "maintenance.auto=false",
            "-c", "gc.auto=0" };

        /// <summary>Environment for every Git child: a promisor (partial-clone) repository never fetches missing objects.</summary>
        public static readonly IReadOnlyDictionary<string, string> Environment = new Dictionary<string, string>
        {
            ["GIT_NO_LAZY_FETCH"] = "1"
        };

        // Git LFS (filter.lfs.* usually comes from the system config) runs its extensions and transfer agents from the
        // repository's own config, so those keys count as repository-defined commands too. Git matches the regex against
        // keys whose section and variable names it has already lower-cased, so lower-case patterns cover every spelling.
        // A partial clone fetches missing objects through the remote's upload-pack or ssh command, both repository-chosen.
        // gc.recentObjectsHook is a shell command gc runs while it packs unreachable objects.
        private const string CommandKeys = "^(filter\\..*\\.(clean|process)|hook\\..*\\.command|lfs\\.extension\\..*\\.(clean|smudge)" +
            "|lfs\\.customtransfer\\..*\\.path|lfs\\.standalonetransferagent|extensions\\.partialclone|remote\\..*\\.promisor" +
            "|gc\\.recentobjectshook)$";

        /// <summary>Global options, then the subcommand with its protective switches, then the caller's arguments.</summary>
        /// <param name="command">The subcommand first, e.g. <c>diff</c>, then its arguments.</param>
        /// <param name="literalPathspecs">False only where a caller deliberately passes a glob pathspec.</param>
        public static List<string> Arguments(IEnumerable<string> command, bool literalPathspecs = true)
        {
            var parts = command.ToList();
            if (parts.Count == 0) throw new ArgumentException("A Git subcommand is required.", nameof(command));
            var result = new List<string> { Prefix[0] };
            if (literalPathspecs) result.Add("--literal-pathspecs");
            result.AddRange(Prefix.Skip(1));
            string verb = parts[0];
            result.Add(verb);
            var rest = parts.Skip(1).ToList();
            if (verb is "diff" or "show" || verb == "log" && rest.Any(part => part is "-p" or "--patch"))
                result.AddRange(new[] { "--no-ext-diff", "--no-textconv" });
            // A submodule's own .git/modules/<x>/config is invisible to the superproject's config read.
            if (verb is "status" or "diff") result.Add("--ignore-submodules=all");
            result.AddRange(rest);
            return result;
        }

        /// <summary>
        /// Null when the repository's Git data names no network path (<see cref="NetworkPathRefusal"/>) and no clean/process
        /// filter, config-defined hook, gc hook, Git LFS command or partial-clone setting comes from the repository's own
        /// config; otherwise the text to show. Reading config runs no repository command. Global and system filters (Git LFS)
        /// stay allowed; any failure to read the config refuses, because they could then not be ruled out.
        /// </summary>
        public static async Task<string?> RepositoryCommandRefusal(string root, string executable = "git")
        {
            if (await NetworkPathRefusal(root, executable).ConfigureAwait(false) is { } network) return network;
            LocalProcessResult result;
            try
            {
                result = await LocalProcess.Run(executable, Arguments(new[] { "config", "--show-scope", "--includes", "-z",
                    "--get-regexp", CommandKeys }), Path.GetFullPath(root), null, 30, environment: Environment).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return Unreadable(error.Message);
            }
            if (result.TimedOut || result.OutputTruncated) return Unreadable("git config did not finish");
            if (result.ExitCode == 1 && result.Stdout.Length == 0) return null;
            if (result.ExitCode != 0) return Unreadable("git config exit " + result.ExitCode + ": " + FirstLine(result.Stderr));
            var tokens = result.Stdout.Split('\0');
            // -z: scope NUL key [LF value] NUL ...; the final NUL leaves one empty token.
            if (tokens.Length % 2 != 1 || tokens[tokens.Length - 1].Length != 0) return Unreadable("unexpected git config output");
            var keys = new List<string>();
            bool partialClone = false;
            for (int i = 0; i + 1 < tokens.Length; i += 2)
            {
                if (tokens[i] is not ("local" or "worktree")) continue;
                int newline = tokens[i + 1].IndexOf('\n');
                string key = newline < 0 ? tokens[i + 1] : tokens[i + 1].Substring(0, newline);
                partialClone |= key == "extensions.partialclone" || (key.StartsWith("remote.", StringComparison.Ordinal)
                    && key.EndsWith(".promisor", StringComparison.Ordinal));
                keys.Add(key + " (" + tokens[i] + " config)");
            }
            if (keys.Count == 0) return null;
            return "Refused: this repository defines its own Git command (" + string.Join(", ", keys) + "). Git runs clean and " +
                "process filters, config-defined hooks and gc hooks, and Git LFS its extensions and transfer agents, on status, " +
                "diff, stage and commit, so the repository could run a program of its own choosing. " + (partialClone ? "Partial clones " +
                "(promisor remotes) are not supported for these actions, because a missing object is fetched with a command the " +
                "repository chooses; use a full clone. " : "") + "Install the filter or hook in the global Git configuration " +
                "instead (Git LFS: git lfs install) or remove the local entry (git config --local --unset <key>).";
        }

        /// <summary>
        /// Null when the index holds no submodule (gitlink, mode 160000); otherwise the text to show. A commit that finds
        /// nothing to commit prints a full status, which runs <c>git status</c> inside every submodule with that submodule's
        /// own config (filters included) and cannot be switched off per call, so writing actions refuse such repositories.
        /// Reading the index with <c>ls-files -s</c> runs no filter; any failure refuses.
        /// </summary>
        public static async Task<string?> SubmoduleRefusal(string root, string executable = "git")
        {
            LocalProcessResult result;
            try
            {
                result = await LocalProcess.Run(executable, Arguments(new[] { "ls-files", "-s", "-z" }), Path.GetFullPath(root), null,
                    60, int.MaxValue, Environment).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return Submodules(error.Message);
            }
            if (!result.Success || result.OutputTruncated)
                return Submodules(result.TimedOut ? "git ls-files did not finish" : "git ls-files exit " + result.ExitCode + ": " +
                    FirstLine(result.Stderr));
            // -z entries: "<mode> <object> <stage>\t<path>" NUL.
            foreach (var entry in result.Stdout.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
                if (entry.StartsWith("160000 ", StringComparison.Ordinal))
                    return "Refused: this repository contains submodules (" + entry.Substring(entry.IndexOf('\t') + 1) + "). Stage and " +
                        "commit are not supported in repositories with submodules, because Git runs status inside each submodule with " +
                        "that submodule's own configuration. Status, history, diff and show remain available.";
            return null;
        }

        private static string Submodules(string reason)
            => "Refused: the repository's index could not be read to rule out submodules (" + reason + "). Stage and commit " +
               "are not supported in repositories with submodules.";

        /// <summary>
        /// Null when no value read from the repository's Git data names a network path; otherwise the text to show. Git opens
        /// such a path when it reads the repository, which connects to that server, so this runs before any Git command in
        /// the repository and starts none there. Read in order: the <c>gitdir:</c> line of a <c>.git</c> file found walking up
        /// from <paramref name="root"/>, the git dir's <c>commondir</c>, then include.path, includeIf.*.path, core.worktree,
        /// core.excludesFile and core.attributesFile from the common <c>config</c>, the git dir's <c>config.worktree</c> and
        /// every existing file they include (each read alone with <c>git config --file &lt;path&gt; --no-includes --null
        /// --list</c> in an empty temporary folder), and last <c>objects/info/alternates</c> with the alternates of each local
        /// alternate. <paramref name="root"/> itself is the operator's choice and may be a network folder. Any failure to read
        /// refuses.
        /// </summary>
        public static async Task<string?> NetworkPathRefusal(string root, string executable = "git")
        {
            string source = root;
            string? scratch = null;
            try
            {
                string? gitDir = null;
                for (var folder = new DirectoryInfo(Path.GetFullPath(root)); folder != null && gitDir == null; folder = folder.Parent)
                {
                    string dotGit = Path.Combine(folder.FullName, ".git");
                    if (File.Exists(dotGit))
                    {
                        source = dotGit;
                        string? line = File.ReadAllLines(dotGit, Encoding.UTF8)
                            .FirstOrDefault(text => text.StartsWith("gitdir:", StringComparison.Ordinal));
                        if (line == null) return null;
                        string value = line.Substring("gitdir:".Length).Trim();
                        if (IsNetworkPath(value)) return Network(value, dotGit);
                        gitDir = Path.GetFullPath(Path.Combine(folder.FullName, value));
                    }
                    // Git passes over a .git folder that is not a repository and keeps walking up.
                    else if (IsGitDirectory(dotGit)) gitDir = dotGit;
                }
                if (gitDir == null) return null;

                string common = gitDir;
                string commonDir = Path.Combine(gitDir, "commondir");
                if (File.Exists(commonDir))
                {
                    source = commonDir;
                    string value = (File.ReadAllLines(commonDir, Encoding.UTF8).FirstOrDefault() ?? "").Trim();
                    if (IsNetworkPath(value)) return Network(value, commonDir);
                    if (value.Length > 0) common = Path.GetFullPath(Path.Combine(gitDir, value));
                }

                var configs = new[] { Path.Combine(common, "config"), Path.Combine(gitDir, "config.worktree") }
                    .Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (configs.Count > 0)
                {
                    scratch = Path.Combine(Path.GetTempPath(), "safegit-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(scratch);
                    // No repository is discovered from the empty folder, so Git reads only the named file.
                    var environment = new Dictionary<string, string>
                    {
                        ["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(scratch)!
                    };
                    foreach (var item in Environment) environment[item.Key] = item.Value;
                    foreach (string config in configs)
                    {
                        source = config;
                        if (await ConfigNetworkPath(config, 0, executable, scratch, environment).ConfigureAwait(false) is { } refusal)
                            return refusal;
                    }
                }

                source = Path.Combine(common, "objects", "info", "alternates");
                return AlternatesNetworkPath(Path.Combine(common, "objects"), 0);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return NetworkUnreadable(source, error.Message);
            }
            finally
            {
                if (scratch != null)
                {
                    try { Directory.Delete(scratch, true); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { /* swallow(cleanup): an empty temporary folder left behind does not change the verdict */ }
                }
            }
        }

        // Git's own limits: includes nest at most 10 deep, alternates at most 5.
        private const int MaxIncludeDepth = 10;
        private const int MaxAlternateDepth = 5;

        private static async Task<string?> ConfigNetworkPath(string file, int depth, string executable, string scratch,
            IReadOnlyDictionary<string, string> environment)
        {
            if (depth > MaxIncludeDepth) return NetworkUnreadable(file, "includes nest deeper than " + MaxIncludeDepth);
            var result = await LocalProcess.Run(executable, Arguments(new[] { "config", "--file", file, "--no-includes", "--null",
                "--list" }), scratch, null, 30, environment: environment).ConfigureAwait(false);
            if (!result.DataComplete) return NetworkUnreadable(file, "git config did not finish");
            if (result.ExitCode != 0) return NetworkUnreadable(file, "git config exit " + result.ExitCode + ": " + FirstLine(result.Stderr));
            // --null: key LF value NUL, or key NUL for a key without a value; the final NUL leaves one empty token.
            var entries = result.Stdout.Split('\0');
            if (entries[entries.Length - 1].Length != 0) return NetworkUnreadable(file, "unexpected git config output");
            foreach (string entry in entries.Take(entries.Length - 1))
            {
                int newline = entry.IndexOf('\n');
                if (newline < 0) continue;
                string key = entry.Substring(0, newline), value = entry.Substring(newline + 1);
                // Every includeIf counts, matched or not: whether a condition matches can change with the environment.
                bool include = key == "include.path" || key.StartsWith("includeif.", StringComparison.Ordinal)
                    && key.EndsWith(".path", StringComparison.Ordinal);
                if (!include && key is not ("core.worktree" or "core.excludesfile" or "core.attributesfile")) continue;
                if (IsNetworkPath(value)) return Network(value, key + " in " + file);
                if (!include || value.Length == 0) continue;
                string target = value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal)
                    ? Path.Combine(Home(), value.Substring(2))
                    : Path.Combine(Path.GetDirectoryName(file)!, value);
                target = Path.GetFullPath(target);
                if (File.Exists(target)
                    && await ConfigNetworkPath(target, depth + 1, executable, scratch, environment).ConfigureAwait(false) is { } nested)
                    return nested;
            }
            return null;
        }

        private static string? AlternatesNetworkPath(string objects, int depth)
        {
            string file = Path.Combine(objects, "info", "alternates");
            if (depth > MaxAlternateDepth || !File.Exists(file)) return null;
            foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '"' && !TryUnquote(line, out line)) return NetworkUnreadable(file, "malformed quoted line " + raw);
                if (IsNetworkPath(line)) return Network(line, file);
                if (AlternatesNetworkPath(Path.GetFullPath(Path.Combine(objects, line)), depth + 1) is { } nested) return nested;
            }
            return null;
        }

        /// <summary>
        /// True for a value that, with / and \ alike, starts with two separators (\\host\share, //host/share), except the
        /// device forms of a local drive or volume (\\?\C:\, \\.\C:\, \\?\Volume{...}\); \\?\UNC\ and \\.\UNC\ are network.
        /// </summary>
        internal static bool IsNetworkPath(string value)
        {
            string path = value.Trim().Replace('/', '\\');
            if (!path.StartsWith("\\\\", StringComparison.Ordinal)) return false;
            if (!path.StartsWith("\\\\?\\", StringComparison.Ordinal) && !path.StartsWith("\\\\.\\", StringComparison.Ordinal))
                return true;
            string device = path.Substring(4);
            bool drive = device.Length >= 2 && char.IsLetter(device[0]) && device[1] == ':';
            return !drive && !device.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGitDirectory(string path)
            => File.Exists(Path.Combine(path, "HEAD")) && (File.Exists(Path.Combine(path, "commondir"))
               || Directory.Exists(Path.Combine(path, "objects")) && Directory.Exists(Path.Combine(path, "refs")));

        private static string Home()
        {
            string? home = System.Environment.GetEnvironmentVariable("HOME");
            return string.IsNullOrEmpty(home) ? System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile) : home!;
        }

        // Git's C quoting in alternates: "..." with \\, \", \a \b \f \n \r \t \v and three-digit octal bytes.
        private static bool TryUnquote(string quoted, out string value)
        {
            value = quoted;
            var bytes = new List<byte>();
            for (int i = 1; i < quoted.Length; i++)
            {
                char c = quoted[i];
                if (c == '"')
                {
                    value = Encoding.UTF8.GetString(bytes.ToArray());
                    return true;
                }
                if (c != '\\')
                {
                    bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
                    continue;
                }
                if (++i >= quoted.Length) return false;
                c = quoted[i];
                int simple = "\\\"abfnrtv".IndexOf(c);
                if (simple >= 0)
                {
                    bytes.Add((byte)"\\\"\a\b\f\n\r\t\v"[simple]);
                    continue;
                }
                if (c < '0' || c > '3' || i + 2 >= quoted.Length || !IsOctal(quoted[i + 1]) || !IsOctal(quoted[i + 2])) return false;
                bytes.Add((byte)((c - '0') * 64 + (quoted[i + 1] - '0') * 8 + (quoted[i + 2] - '0')));
                i += 2;
            }
            return false;
        }

        private static bool IsOctal(char c) => c >= '0' && c <= '7';

        private static string Network(string value, string source)
            => "Refused: the repository's Git data names the network path " + value + " (" + source + "). Git would open it " +
               "when it reads the repository; network paths in repository data are not supported; use a local copy.";

        private static string NetworkUnreadable(string source, string reason)
            => "Refused: the repository's Git data could not be read to rule out network paths (" + source + ": " + reason +
               "). Fix the repository or use a local copy.";

        private static string Unreadable(string reason)
            => "Refused: the repository's Git configuration could not be read to rule out repository-defined filters, Git LFS " +
               "commands, config-defined hooks, gc hooks and partial-clone settings (" +
               reason + "). Fix the configuration; Git 2.26 or newer is required.";

        private static string FirstLine(string text)
        {
            var trimmed = text.Trim();
            int newline = trimmed.IndexOfAny(new[] { '\r', '\n' });
            return newline < 0 ? trimmed : trimmed.Substring(0, newline);
        }
    }
}
