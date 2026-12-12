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
    // textconv and the mailmap, and switches automatic maintenance and gc off, so a commit starts no background maintenance.
    // Clean/process filters, config-defined hooks (hook.<name>.command, not covered by core.hooksPath), gc hooks
    // (gc.recentObjectsHook), the commands Git LFS reads from the repository and partial-clone settings cannot be switched
    // off per call, so a repository that defines them in its own config is refused before any other Git command. A
    // repository whose Git data (.git file, commondir, config and its includes, alternates) names a network path, or that
    // holds a symbolic link or junction, is refused before Git reads it. Every invocation also runs with
    // GIT_NO_LAZY_FETCH=1, so a missing object is never fetched through a repository-chosen transport command.
    public static class SafeGit
    {
        // Hooks point at an absolute directory that is never created: a relative value such as NUL resolves against the working
        // tree, where a repository could ship a folder of that name with hook scripts in it.
        private static readonly string NoHooks = Path.Combine(AppContext.BaseDirectory, "no-hooks-" + Guid.NewGuid().ToString("N"))
            .Replace('\\', '/');

        private static readonly string[] Prefix = { "--no-pager", "-c", "color.ui=false", "-c", "core.quotepath=false",
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=" + NoHooks, "-c", "commit.gpgsign=false",
            "-c", "log.showSignature=false", "-c", "safe.bareRepository=explicit", "-c", "maintenance.auto=false",
            "-c", "gc.auto=0", "-c", "log.mailmap=false" };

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
        /// Null when the repository's Git data names only local paths and holds no link; otherwise the text to show. Git opens
        /// the paths it reads from that data, and opening a network path connects to that server, so this runs before any Git
        /// command in the repository and starts none there. Every value is classified by its text alone before anything on
        /// disk is touched: only X:\ paths, relative paths and the device forms \\?\X:\, \\.\X:\ and \\?\Volume{...} without
        /// .. segments are local; every other value that starts with a separator (\\host, //host, \??\, \\?\UNC\, \\.\pipe)
        /// is refused. Checked for every .git from <paramref name="root"/> up to the drive root (Git skips a .git folder it
        /// does not accept, so a nearer one cannot hide a farther one): the gitdir: line of a .git file, the git dir's
        /// commondir, include.path, includeIf.*.path, core.worktree, core.excludesFile, core.attributesFile, diff.orderFile
        /// and mailmap.file in the common config, the git dir's config.worktree and every file they include (each read alone
        /// with <c>git config --file &lt;path&gt; --no-includes --null --list</c> in an empty temporary folder),
        /// objects/info/alternates with the alternates of each local alternate, and that no entry of a git dir or object
        /// store, and no folder on the way to one, is a symbolic link or junction. <paramref name="root"/> and its parent
        /// folders are the operator's choice and may be a network folder. Any failure to read refuses.
        /// </summary>
        public static async Task<string?> NetworkPathRefusal(string root, string executable = "git")
        {
            using var check = new RepositoryDataCheck(Path.GetFullPath(root), executable);
            try
            {
                await check.Run().ConfigureAwait(false);
                return null;
            }
            catch (DataRefused refused)
            {
                return refused.Message;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return "Refused: the repository's Git data could not be read to rule out network paths (" + check.Source + ": " +
                    error.Message + "). Fix the repository or use a local copy.";
            }
        }

        private enum PathForm { Relative, Local, Refused }

        // Lexical only: nothing on disk is touched, so classifying a value never opens it.
        private static PathForm Classify(string value)
        {
            string path = value.Trim().Replace('/', '\\');
            if (path.Length >= 2 && IsDriveLetter(path[0]) && path[1] == ':') return PathForm.Local;
            if (path.Length == 0 || path[0] != '\\') return PathForm.Relative;
            if (!IsDevicePath(path)) return PathForm.Refused;
            // \\.\ paths are normalised by Windows, so \\.\C:\..\UNC\host reaches a server; no device form may carry "..".
            string device = path.Substring(4);
            if (HasParentSegment(device)) return PathForm.Refused;
            bool drive = device.Length >= 2 && IsDriveLetter(device[0]) && device[1] == ':' && (device.Length == 2 || device[2] == '\\');
            return drive || device.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) ? PathForm.Local : PathForm.Refused;
        }

        private static bool IsDevicePath(string path)
        {
            string normalized = path.Replace('/', '\\');
            return normalized.StartsWith("\\\\?\\", StringComparison.Ordinal) || normalized.StartsWith("\\\\.\\", StringComparison.Ordinal);
        }

        private static bool HasParentSegment(string path) => path.Replace('/', '\\').Split('\\').Any(segment => segment.Trim() == "..");

        private static bool IsDriveLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

        private sealed class DataRefused : Exception
        {
            internal DataRefused(string message) : base(message) { }
        }

        // One walk over the repository data; refusals are thrown as DataRefused and become the returned text.
        private sealed class RepositoryDataCheck : IDisposable
        {
            // Git's own limits: includes nest at most 10 deep, alternates at most 5.
            private const int MaxIncludeDepth = 10;
            private const int MaxAlternateDepth = 5;
            private const string InstallPrefix = "%(prefix)/";
            // The link scan visits at most this many entries; a larger git dir is refused rather than scanned for long.
            private const int MaxScannedEntries = 50000;
            private int scannedEntries;
            private static readonly string[] PathKeys =
                { "core.worktree", "core.excludesfile", "core.attributesfile", "diff.orderfile", "mailmap.file" };

            private readonly string root;
            private readonly string executable;
            private readonly HashSet<string> trusted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private string? scratch;
            private Dictionary<string, string>? environment;
            private bool deviceBase;

            internal string Source { get; private set; }

            internal RepositoryDataCheck(string root, string executable)
            {
                this.root = root;
                this.executable = executable;
                Source = root;
                for (var folder = new DirectoryInfo(root); folder != null; folder = folder.Parent) trusted.Add(Key(folder.FullName));
            }

            internal async Task Run()
            {
                for (var folder = new DirectoryInfo(root); folder != null; folder = folder.Parent)
                {
                    string dotGit = Path.Combine(folder.FullName, ".git");
                    Source = dotGit;
                    var attributes = Attributes(dotGit);
                    if (attributes == null) continue;
                    RefuseLink(dotGit, attributes.Value);
                    string gitDir = dotGit;
                    if ((attributes.Value & FileAttributes.Directory) == 0)
                    {
                        string? line = File.ReadAllLines(dotGit, Encoding.UTF8)
                            .FirstOrDefault(text => text.StartsWith("gitdir:", StringComparison.Ordinal));
                        if (line == null) continue;
                        gitDir = Join(folder.FullName, line.Substring("gitdir:".Length).Trim(), dotGit + " (gitdir)");
                    }
                    await CheckGitDirectory(gitDir).ConfigureAwait(false);
                }
            }

            private async Task CheckGitDirectory(string gitDir)
            {
                if (!scanned.Add(Key(gitDir))) return;
                deviceBase |= IsDevicePath(gitDir);
                RefuseLinkedFolders(gitDir);
                if (!Directory.Exists(gitDir)) return;
                ScanForLinks(gitDir);

                string common = gitDir;
                string commonDir = Path.Combine(gitDir, "commondir");
                if (File.Exists(commonDir))
                {
                    Source = commonDir;
                    string value = (File.ReadAllLines(commonDir, Encoding.UTF8).FirstOrDefault() ?? "").Trim();
                    if (value.Length > 0)
                    {
                        common = Join(gitDir, value, commonDir);
                        deviceBase |= IsDevicePath(common);
                        RefuseLinkedFolders(common);
                        if (Directory.Exists(common)) ScanForLinks(common);
                    }
                }

                foreach (string config in new[] { Path.Combine(common, "config"), Path.Combine(gitDir, "config.worktree") })
                {
                    Source = config;
                    if (File.Exists(config)) await CheckConfig(config, 0).ConfigureAwait(false);
                }
                CheckAlternates(Path.Combine(common, "objects"), 0);
            }

            private async Task CheckConfig(string file, int depth)
            {
                if (depth > MaxIncludeDepth) throw new IOException("includes nest deeper than " + MaxIncludeDepth);
                string folder = Scratch();
                var result = await LocalProcess.Run(executable, Arguments(new[] { "config", "--file", file, "--no-includes", "--null",
                    "--list" }), folder, null, 30, environment: environment).ConfigureAwait(false);
                if (!result.DataComplete) throw new IOException(file + ": git config did not finish");
                if (result.ExitCode != 0) throw new IOException(file + ": git config exit " + result.ExitCode + ": " + FirstLine(result.Stderr));
                // --null: key LF value NUL, or key NUL for a key without a value; the final NUL leaves one empty token.
                var entries = result.Stdout.Split('\0');
                if (entries[entries.Length - 1].Length != 0) throw new IOException(file + ": unexpected git config output");
                foreach (string entry in entries.Take(entries.Length - 1))
                {
                    int newline = entry.IndexOf('\n');
                    if (newline < 0) continue;
                    string key = entry.Substring(0, newline), value = entry.Substring(newline + 1);
                    // Every includeIf counts, matched or not: whether a condition matches can change with the environment.
                    bool include = key == "include.path" || key.StartsWith("includeif.", StringComparison.Ordinal)
                        && key.EndsWith(".path", StringComparison.Ordinal);
                    if (!include && Array.IndexOf(PathKeys, key) < 0) continue;
                    // A path setting may be marked optional; an include path takes the prefix literally, as Git does.
                    if (!include && value.StartsWith(":(optional)", StringComparison.Ordinal)) value = value.Substring(":(optional)".Length);
                    string where = key + " in " + file;
                    // Git replaces a leading %(prefix)/ with its installation folder and keeps the rest, so only a rest that
                    // is a drive-letter or relative path stays local. An include could climb back into the repository from
                    // there to a file this check would not read, so every include that uses %(prefix) is refused.
                    if (value.Contains("%(prefix)"))
                    {
                        if (include) throw Network(value, where);
                        string rest = value.StartsWith(InstallPrefix, StringComparison.Ordinal) ? value.Substring(InstallPrefix.Length) : value;
                        string trimmed = rest.Trim();
                        if (rest.Contains("%(prefix)") || trimmed.StartsWith("/", StringComparison.Ordinal)
                            || trimmed.StartsWith("\\", StringComparison.Ordinal) || Classify(rest) == PathForm.Refused)
                            throw Network(value, where);
                        continue;
                    }
                    if (value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
                    {
                        // The operator's own home folder; an included file there is read like any other.
                        string home = Home();
                        if (!include || Classify(home) != PathForm.Local) continue;
                        string target = Path.GetFullPath(Path.Combine(home, value.Substring(2)));
                        if (Classify(target) != PathForm.Local || HasParentSegment(value) && IsDevicePath(home)) throw Network(value, where);
                        await ReadInclude(target, depth).ConfigureAwait(false);
                        continue;
                    }
                    var form = Classify(value);
                    if (form == PathForm.Refused || form == PathForm.Relative && deviceBase && HasParentSegment(value))
                        throw Network(value, where);
                    if (include) await ReadInclude(Join(Path.GetDirectoryName(file)!, value, where), depth).ConfigureAwait(false);
                }
            }

            private async Task ReadInclude(string target, int depth)
            {
                RefuseLinkedFolders(target);
                if (File.Exists(target)) await CheckConfig(target, depth + 1).ConfigureAwait(false);
            }

            private void CheckAlternates(string objects, int depth)
            {
                string file = Path.Combine(objects, "info", "alternates");
                if (depth > MaxAlternateDepth || !File.Exists(file)) return;
                Source = file;
                foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (line[0] == '"' && !TryUnquote(line, out line)) throw new IOException(file + ": malformed quoted line " + raw);
                    string alternate = Join(objects, line, file);
                    RefuseLinkedFolders(alternate);
                    if (!Directory.Exists(alternate)) continue;
                    if (scanned.Add(Key(alternate))) ScanForLinks(alternate, objectStore: true);
                    CheckAlternates(alternate, depth + 1);
                    Source = file;
                }
            }

            // Lexical: the value is classified before the joined path is used, and a device-form base cannot be left with "..".
            private string Join(string folder, string value, string where)
            {
                var form = Classify(value);
                if (form == PathForm.Refused || form == PathForm.Relative && IsDevicePath(folder) && HasParentSegment(value))
                    throw Network(value, where);
                string joined = Path.GetFullPath(Path.Combine(folder, value));
                if (Classify(folder) == PathForm.Local && Classify(joined) != PathForm.Local) throw Network(value, where);
                return joined;
            }

            // Every folder on the way to a path outside the operator's chosen root chain, from the top, without following one.
            private void RefuseLinkedFolders(string path)
            {
                var chain = new List<string>();
                for (var item = new DirectoryInfo(path); item != null; item = item.Parent)
                {
                    if (trusted.Contains(Key(item.FullName))) break;
                    chain.Add(item.FullName);
                }
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    if (!verified.Add(Key(chain[i]))) continue;
                    var attributes = Attributes(chain[i]);
                    if (attributes == null) return;
                    RefuseLink(chain[i], attributes.Value);
                }
            }

            // Loose-object fan-out folders, packs and Git LFS objects can hold many entries, and Git opens each by name, which
            // follows a file link. Their entries are refused on the reparse-point attribute the enumeration already returns,
            // without reading each link; the 50,000-entry cap bounds the walk.
            private void ScanForLinks(string folder, bool objectStore = false)
            {
                var pending = new Stack<(DirectoryInfo Folder, string Relative, bool Bulk)>();
                pending.Push((new DirectoryInfo(folder), objectStore ? "objects" : "", false));
                while (pending.Count > 0)
                {
                    var (current, relative, bulk) = pending.Pop();
                    foreach (var entry in current.EnumerateFileSystemInfos())
                    {
                        if (++scannedEntries > MaxScannedEntries)
                            throw new DataRefused("Refused: the repository's Git folders hold more than " + MaxScannedEntries +
                                " entries to check for symbolic links and junctions (" + folder + "). Run git gc in the " +
                                "repository, or use a smaller copy.");
                        if (bulk && (entry.Attributes & FileAttributes.ReparsePoint) != 0) throw Linked(entry.FullName);
                        RefuseLink(entry.FullName, entry.Attributes);
                        string path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                        if (entry is DirectoryInfo child) pending.Push((child, path, bulk || OpenedOnlyByName(path)));
                    }
                }
            }

            private static bool OpenedOnlyByName(string relative)
                => relative == "objects/pack" || relative == "lfs/objects" || relative.Length == "objects/xx".Length
                   && relative.StartsWith("objects/", StringComparison.Ordinal) && Uri.IsHexDigit(relative[8]) && Uri.IsHexDigit(relative[9]);

            private static void RefuseLink(string path, FileAttributes attributes)
            {
                if ((attributes & FileAttributes.ReparsePoint) == 0) return;
#if !NETFRAMEWORK
                // Cloud-file placeholders are reparse points too; only links redirect to another place.
                FileSystemInfo item = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
                if (item.LinkTarget == null) return;
#endif
                throw Linked(path);
            }

            private static DataRefused Linked(string path)
                => new DataRefused("Refused: the repository's Git data contains a symbolic link or junction (" + path + "), " +
                    "which Git would follow; links in repository data are not supported; use a local copy.");

            private static FileAttributes? Attributes(string path)
            {
                try { return File.GetAttributes(path); }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
            }

            private string Scratch()
            {
                if (scratch != null) return scratch;
                scratch = Path.Combine(Path.GetTempPath(), "safegit-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(scratch);
                // No repository is discovered from the empty folder, so Git reads only the named file.
                environment = new Dictionary<string, string> { ["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(scratch)! };
                foreach (var item in SafeGit.Environment) environment[item.Key] = item.Value;
                return scratch;
            }

            private static string Key(string path) => path.TrimEnd('\\', '/');

            private static DataRefused Network(string value, string source)
                => new DataRefused("Refused: the repository's Git data names the network or device path " + value + " (" + source +
                    "). Git would open it when it reads the repository; network paths in repository data are not supported; " +
                    "use a local copy.");

            public void Dispose()
            {
                if (scratch == null) return;
                try { Directory.Delete(scratch, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { /* swallow(cleanup): an empty temporary folder left behind does not change the verdict */ }
            }
        }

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
