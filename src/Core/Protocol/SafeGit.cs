using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TiaMcp.Shared;

namespace TiaMcp.Core.Protocol
{
    // One Git entry point for repositories that may come from outside (customer archives, VCI workspaces). The prefix
    // neutralises repository-local fsmonitor, hooks, signing and signature display (gpg.program), external diff and
    // textconv; clean/process filters, config-defined hooks (hook.<name>.command, not covered by core.hooksPath),
    // the commands Git LFS reads from the repository and partial-clone settings cannot be switched off per call, so a
    // repository that defines them in its own config is refused before any other Git command. Every invocation also runs
    // with GIT_NO_LAZY_FETCH=1, so a missing object is never fetched through a repository-chosen transport command.
    public static class SafeGit
    {
        // Hooks point at an absolute directory that is never created: a relative value such as NUL resolves against the working
        // tree, where a repository could ship a folder of that name with hook scripts in it.
        private static readonly string NoHooks = Path.Combine(AppContext.BaseDirectory, "no-hooks-" + Guid.NewGuid().ToString("N"))
            .Replace('\\', '/');

        private static readonly string[] Prefix = { "--no-pager", "-c", "color.ui=false", "-c", "core.quotepath=false",
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=" + NoHooks, "-c", "commit.gpgsign=false",
            "-c", "log.showSignature=false", "-c", "safe.bareRepository=explicit" };

        /// <summary>Environment for every Git child: a promisor (partial-clone) repository never fetches missing objects.</summary>
        public static readonly IReadOnlyDictionary<string, string> Environment = new Dictionary<string, string>
        {
            ["GIT_NO_LAZY_FETCH"] = "1"
        };

        // Git LFS (filter.lfs.* usually comes from the system config) runs its extensions and transfer agents from the
        // repository's own config, so those keys count as repository-defined commands too. Git matches the regex against
        // keys whose section and variable names it has already lower-cased, so lower-case patterns cover every spelling.
        // A partial clone fetches missing objects through the remote's upload-pack or ssh command, both repository-chosen.
        private const string CommandKeys = "^(filter\\..*\\.(clean|process)|hook\\..*\\.command|lfs\\.extension\\..*\\.(clean|smudge)" +
            "|lfs\\.customtransfer\\..*\\.path|lfs\\.standalonetransferagent|extensions\\.partialclone|remote\\..*\\.promisor)$";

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
        /// Null when no clean/process filter, config-defined hook, Git LFS command or partial-clone setting comes from the
        /// repository's own config; otherwise the text to show. Reading config runs no repository command. Global and system
        /// filters (Git LFS) stay allowed; any failure to read the config refuses, because they could then not be ruled out.
        /// </summary>
        public static async Task<string?> RepositoryCommandRefusal(string root, string executable = "git")
        {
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
                "process filters and config-defined hooks, and Git LFS its extensions and transfer agents, on status, diff, stage " +
                "and commit, so the repository could run a program of its own choosing. " + (partialClone ? "Partial clones " +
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

        private static string Unreadable(string reason)
            => "Refused: the repository's Git configuration could not be read to rule out repository-defined filters, Git LFS " +
               "commands, config-defined hooks and partial-clone settings (" +
               reason + "). Fix the configuration; Git 2.26 or newer is required.";

        private static string FirstLine(string text)
        {
            var trimmed = text.Trim();
            int newline = trimmed.IndexOfAny(new[] { '\r', '\n' });
            return newline < 0 ? trimmed : trimmed.Substring(0, newline);
        }
    }
}
