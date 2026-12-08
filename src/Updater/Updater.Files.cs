#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TiaMcp.Versioning;

namespace TiaMcp.Updater
{
    public static partial class UpdaterEngine
    {

        private static Dictionary<string, string> InstalledInventory(string root)
        {
            var inventory = new Dictionary<string, string>(StringComparer.Ordinal);
            string record = Combine(root, "manifest/release-file-hashes.json");
            if (ExistsFile(record))
            {
                var hashes = ReadJson<InventoryFileList>(record);
                if (hashes != null && hashes.Files != null) foreach (KeyValuePair<string, string> item in hashes.Files) inventory[item.Key] = item.Value;
                inventory["manifest/release-file-hashes.json"] = HashFile(record);
                return inventory;
            }
            foreach (string name in new[] { "release-build.json", "multi-version-build.json", "configurator-build.json" })
            {
                string path = Combine(root, "manifest/" + name);
                if (!ExistsFile(path)) continue;
                var manifest = ReadJson<InventoryRecord>(path) ?? throw new InvalidDataException("Missing build inventory in " + path);
                foreach (InventoryRecord row in (manifest.RuntimeFiles ?? new List<InventoryRecord>()).Concat(manifest.Files ?? new List<InventoryRecord>()))
                    if (row?.Path is { Length: > 0 } file && row.Sha256 is { Length: > 0 } hash) inventory[file] = hash;
                // The record itself is owned too. A retired build record must be
                // removable after its older runtime inventory has been consumed.
                inventory["manifest/" + name] = HashFile(path);
            }
            return inventory;
        }

        private static void SwitchPackage(string root, DeliveryManifest installed, string package, DeliveryRules rules, string[] verified,
                Dictionary<string, string> newFiles, UpdaterOptions options, Action<string> say)
        {
            string previousRoot = Combine(root, ".previous");
            bool createdPreviousRoot = !DirectoryExists(previousRoot);
            using var active = LockSwitch(root);
            if ((HasSwitchJournal(root) && !ReadSwitchJournal(root).Committed) || ReadJson<DeliveryManifest>(DeliveryFilePath(root))?.Package != installed
                    .Package)
                throw new IOException("The installation changed during staging. Run the updater again.");

            string stage = CheckedPath(root, ".staged");
            string stagedNew = Combine(stage, "new");
            string backup = CheckedPath(root, ".previous/" + installed.Package);
            string receipt = CheckedPath(root, ".previous/" + installed.Package + ".update-receipt.json");
            // Reuse only a fresh payload. Unrelated debris from committed cleanup can remain until cleanup is retried.
            RemoveTree(stagedNew, clearReadOnly: true);
            RemoveTree(Combine(stage, "switch.json.tmp"), clearReadOnly: true);
            SwitchJournal? journal = null;
            try
            {
                CopyPackage(package, stagedNew, verified, options.BeforeDeployFile);
                VerifyPackage(stagedNew, rules, newFiles);
                var units = StageUnits(root, stagedNew, rules, newFiles, say);
                StageRecoveryUpdater(stage);
                say(UpdaterText.Bilingual("Backup", "backing up install") + ": " + backup);
                RemoveTree(backup, clearReadOnly: true);
                RetryLocked(() => File.Delete(Prefix(receipt)));
                var plan = new SwitchJournal { Package = installed.Package, Units = units };
                WriteSwitchJournal(root, plan);
                journal = plan;
                CreateDirectory(backup);
                WriteJson(receipt, newFiles);

                say(UpdaterText.Bilingual("SwitchUnits", "switching verified delivery files and directories"));
                SwitchUnits(root, backup, stagedNew, units, options.BeforeSwitchStep);
                RetryLocked(() => Directory.SetLastWriteTimeUtc(Prefix(backup), DateTime.UtcNow));
                var now = ReadJson<DeliveryManifest>(DeliveryFilePath(root)) ?? throw new InvalidDataException("Missing installed delivery manifest.");
                say(UpdaterText.Bilingual("UpdateDone", "DONE") + ": " + installed.Release + " -> " + now.Release + "; -Rollback restores " + installed.Package
                        + ".");
                journal.Committed = true;
                WriteSwitchJournal(root, journal);
            }
            catch when (!options.SimulateSwitchCrashForTest)
            {
                if (journal != null) UndoRenames(root, journal, backup);
                try
                {
                    if (journal != null) DiscardUndoneBackup(backup, say);
                    CleanStage(stage);
                    if (createdPreviousRoot)
                    {
                        active.Dispose();
                        if (GetEntries(previousRoot).Length == 0) Directory.Delete(Prefix(previousRoot), false);
                    }
                }
                catch (Exception cleanup) when (cleanup is IOException || cleanup is UnauthorizedAccessException)
                { say(UpdaterText.Bilingual("SwitchCleanup", "could not finish switch cleanup") + ": " + cleanup.Message); }
                throw;
            }
            CleanCommittedSwitch(root, backup, say);
        }

        private static void StageRecoveryUpdater(string stage)
        {
            string source = typeof(UpdaterEngine).Assembly.Location;
            string image = CheckedPath(stage, "TiaMcp.Updater.exe");
            string config = CheckedPath(stage, "TiaMcp.Updater.exe.config");
            // Cleanup may have left an identical recovery executable open for reading.
            if (ExistsFile(image) && HashFile(image) == HashFile(source) && ExistsFile(config) == ExistsFile(source + ".config")
                && (!ExistsFile(config) || HashFile(config) == HashFile(source + ".config"))) return;
            RemoveTree(image, clearReadOnly: true);
            RemoveTree(config, clearReadOnly: true);
            UpdaterFileStaging.CopyTo(source, stage, "TiaMcp.Updater.exe");
        }

        private static void CleanCommittedSwitch(string root, string backup, Action<string> say)
        {
            string previous = Combine(root, ".previous");
            string stage = Combine(root, ".staged");
            WarnOnCleanupFailure(previous, say, () => PruneBackups(previous, backup, say));
            WarnOnCleanupFailure(stage, say, () => CleanStage(stage));
        }

        private static void WarnOnCleanupFailure(string path, Action<string> say, Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                say(UpdaterText.Bilingual("CommittedCleanupWarning", "warning: update committed, cleanup incomplete") + " — " + path + ": " + error.Message);
            }
        }

        private static void SwitchUnits(string root, string backup, string stagedNew, List<SwitchUnit> units, Action<string>? beforeStep)
        {
            foreach (var unit in units)
            {
                string name = Present(unit.Name, "switch unit name");
                string live = Combine(root, name);
                if (unit.HadOld)
                {
                    MoveUnit(live, Combine(backup, name), () => beforeStep?.Invoke("out:" + name));
                }
                if (unit.HasNew)
                {
                    MoveUnit(Combine(stagedNew, name), live, () => beforeStep?.Invoke("in:" + name));
                }
            }
        }

        private static List<SwitchUnit> StageUnits(string root, string stagedNew, DeliveryRules rules, Dictionary<string, string> newFiles, Action<string> say)
        {
            var oldFiles = InstalledInventory(root);
            var removable = oldFiles.Where(file => Matches(file.Key, rules.LegacyCleanup)
                || file.Key.StartsWith("runtime/", StringComparison.Ordinal) || file.Key.StartsWith("manifest/", StringComparison.Ordinal))
                .ToDictionary(file => file.Key, file => file.Value, StringComparer.OrdinalIgnoreCase);
            var delivered = new HashSet<string>(newFiles.Keys, StringComparer.OrdinalIgnoreCase);
            var names = newFiles.Keys.Concat(oldFiles.Keys).Where(path => !IsProtectedRoot(path))
                .Select(path => path.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name.Equals("TiaOpenness.exe", StringComparison.OrdinalIgnoreCase) ? 2 :
                    name.Equals("runtime", StringComparison.OrdinalIgnoreCase) ? 1 : 0).ThenBy(name => name, StringComparer.Ordinal);
            var units = new List<SwitchUnit>();
            foreach (string name in names)
            {
                string live = OwnedPath(root, name);
                bool hadOld = ExistsAny(live);
                if (hadOld) Carry(live);
                units.Add(new SwitchUnit { Name = name, HadOld = hadOld, HasNew = ExistsAny(Combine(stagedNew, name)) });
            }
            return units;

            void Carry(string path)
            {
                string relative = RelativeTo(root, path);
                if ((File.GetAttributes(Prefix(path)) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Reparse point in package path: " + relative);
                if (DirectoryExists(path))
                {
                    string[] entries = GetEntries(path);
                    if (entries.Length == 0) CreateDirectory(Combine(stagedNew, relative));
                    foreach (string entry in entries) Carry(entry);
                    return;
                }
                if (delivered.Contains(relative)) return;
                if (removable.TryGetValue(relative, out var hash))
                {
                    if (string.Equals(HashFile(path), hash, StringComparison.OrdinalIgnoreCase)) return;
                    say(UpdaterText.Bilingual("PreserveModified", "preserving modified file") + ": " + relative);
                }
                string target = Combine(stagedNew, relative);
                CreateDirectory(Path.GetDirectoryName(target));
                RetryLocked(() => File.Copy(Prefix(path), Prefix(target), false));
            }
        }

        private static FileStream LockSwitch(string root)
        {
            // A second updater must not undo a live switch. Windows releases this handle even on process exit.
            string path = CheckedPath(root, ".previous/switch in progress.lock");
            CreateDirectory(Path.GetDirectoryName(path));
            return new FileStream(Prefix(path), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        private static void WriteSwitchJournal(string root, SwitchJournal journal)
        {
            string path = Combine(root, SwitchJournalPath);
            string temporary = path + ".tmp";
            using (var output = new FileStream(Prefix(temporary), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer(typeof(SwitchJournal)).WriteObject(output, journal);
                output.Flush(true);
            }
            if (ExistsFile(path)) RetryLocked(() => File.Replace(Prefix(temporary), Prefix(path), null));
            else RetryLocked(() => File.Move(Prefix(temporary), Prefix(path)));
        }

        private static SwitchJournal ReadSwitchJournal(string root)
        {
            string path = CheckedPath(root, SwitchJournalPath);
            using var input = RetryLocked(() => File.OpenRead(Prefix(path)));
            var header = (SwitchJournalFormat?)JsonSerializer(typeof(SwitchJournalFormat)).ReadObject(input);
            if (header?.FormatVersion != SwitchJournalFormat.Current)
                throw new InvalidDataException("Unsupported switch journal formatVersion " + (header?.FormatVersion ?? 0) + " in " + path);
            input.Position = 0;
            var journal = (SwitchJournal?)JsonSerializer(typeof(SwitchJournal)).ReadObject(input);
            if (journal == null || !IsSafePackageName(journal.Package) || journal.Units == null)
                throw new InvalidDataException("Invalid update switch journal: " + path);
            return journal;
        }

        internal static void RecoverInterruptedSwitch(string root, Action<string> say)
        {
            if (!HasSwitchJournal(root)) return;
            if (IsSourceCheckout(root)) throw new InvalidOperationException("The updater only recovers an installed delivery.");
            using var active = LockSwitch(root);
            if (!HasSwitchJournal(root)) return;
            var journal = ReadSwitchJournal(root);
            string backup = CheckedPath(root, ".previous/" + journal.Package);
            if (journal.Committed)
            {
                CleanCommittedSwitch(root, backup, say);
                return;
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var unit in Present(journal.Units, "switch journal units"))
            {
                if (unit?.Name is not { } name || !IsSafeRelativePath(name) || name.Contains("/") || IsProtectedRoot(name) || !names.Add(name))
                    throw new InvalidDataException("Invalid unit in " + SwitchJournalPath);
                OwnedPath(root, name);
                CheckedPath(root, ".staged/new/" + name);
                CheckedPath(root, ".previous/" + journal.Package + "/" + name);
            }
            UndoRenames(root, journal, backup);
            DiscardUndoneBackup(backup, say);
            CleanStage(Combine(root, ".staged"));
        }

        private static void UndoRenames(string root, SwitchJournal journal, string backup)
        {
            try
            {
                // Each rename consumes its source. These same tests still work after an interrupted undo.
                foreach (var unit in Present(journal.Units, "switch journal units").AsEnumerable().Reverse())
                {
                    string name = Present(unit.Name, "switch unit name");
                    string live = Combine(root, name);
                    string old = Combine(backup, name);
                    string staged = Combine(root, ".staged/new/" + name);
                    bool movedOut = unit.HadOld && ExistsAny(old);
                    if (unit.HasNew && (!unit.HadOld || movedOut) && !ExistsAny(staged) && ExistsAny(live))
                        MoveUnit(live, staged);
                    if (movedOut) MoveUnit(old, live);
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("Update failed and rollback also failed: " + error.Message, error);
            }
        }

        private static void DiscardUndoneBackup(string backup, Action<string> say)
        {
            if (DirectoryExists(backup)) RetryLocked(() => Directory.Delete(Prefix(backup), false));
            RetryLocked(() => File.Delete(Prefix(backup + ".update-receipt.json")));
            say(UpdaterText.Bilingual("InterruptedRollback", "interrupted replacement rolled back from") + " " + backup);
        }

        private static void MoveUnit(string from, string to, Action? beforeAttempt = null)
        {
            try
            {
                RetryLocked(() =>
                {
                    beforeAttempt?.Invoke();
                    if (DirectoryExists(from)) Directory.Move(Prefix(from), Prefix(to));
                    else File.Move(Prefix(from), Prefix(to));
                    return true;
                }, unitRename: true);
            }
            catch (IOException error) when (error.Message.IndexOf(Path.GetFileName(from), StringComparison.OrdinalIgnoreCase) < 0)
            {
                throw new IOException("Could not rename " + from + " to " + to + ": " + error.Message, error);
            }
        }

        private static void CleanStage(string stage)
        {
            if (!DirectoryExists(stage)) return;
            // Keep the journal until cleanup can no longer affect the recovered installation.
            foreach (string name in new[] { "new", "TiaMcp.Updater.exe", "TiaMcp.Updater.exe.config", "switch.json.tmp" })
                RemoveTree(Combine(stage, name), clearReadOnly: true);
            RetryLocked(() => File.Delete(Prefix(Combine(stage, "switch.json"))));
            RetryLocked(() => Directory.Delete(Prefix(stage), false));
        }

        private static T RetryLocked<T>(Func<T> operation, bool unitRename = false)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return operation(); }
                catch (IOException ex) when (attempt < 5 && ((ex.HResult & 0xffff) == 32 || (ex.HResult & 0xffff) == 33))
                { Thread.Sleep(200); }
                catch (Exception ex) when (unitRename && attempt < 5 &&
                    (ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xffff) == 5)))
                { Thread.Sleep(500 * attempt); }
            }
        }

        internal static void RetryLocked(Action operation)
        {
            RetryLocked(() => { operation(); return true; });
        }

        private static void RemoveOwnedFile(string root, string relative, string expected, Action<string> say)
        {
            string path = OwnedPath(root, relative);
            if (!ExistsFile(path)) return;
            if (!string.Equals(HashFile(path), expected, StringComparison.OrdinalIgnoreCase)) {
                say(UpdaterText.Bilingual("PreserveModified", "preserving modified file") + ": " + relative); return; }
            RetryLocked(() => File.Delete(Prefix(path)));
            var parent = Path.GetDirectoryName(path);
            while (parent != null && IsWithin(parent, NormalizeForCompare(root)) && !string
                    .Equals(NormalizeForCompare(parent), NormalizeForCompare(root), StringComparison.OrdinalIgnoreCase))
            {
                if (GetEntries(parent).Length != 0) break;
                RetryLocked(() => Directory.Delete(Prefix(parent), false));
                parent = Path.GetDirectoryName(parent);
            }
        }

        private static void RemoveAddedFiles(string root, string backup, Dictionary<string, string> receipt, Action<string> say)
        {
            foreach (KeyValuePair<string, string> file in receipt)
                if (!ExistsFile(OwnedPath(backup, file.Key))) RemoveOwnedFile(root, file.Key, file.Value, say);
        }

        private static int Rollback(string root, DeliveryManifest installed, string previousRoot, UpdaterOptions options, Action<string> say, Func<string,
                IList<string>>? runningProcesses)
        {
            if (!DirectoryExists(previousRoot)) throw new InvalidOperationException("Nothing to roll back to (.previous is missing).");
            string[] backups = GetDirectories(previousRoot).OrderByDescending(Directory.GetLastWriteTimeUtc).ToArray();
            if (backups.Length == 0) throw new InvalidOperationException("Nothing to roll back to (.previous is empty).");
            string backup = backups[0];
            var prior = ReadJson<DeliveryManifest>(DeliveryFilePath(backup));
            if (prior == null) throw new InvalidOperationException("Backup has no manifest/delivery.json: " + backup);
            RequireStopped(root, runningProcesses);
            say(UpdaterText.Bilingual("RollingBack", "rolling back") + ": " + installed.Release + " -> " + prior.Release + " from " + backup);
            Dictionary<string, string> receipt = ReadReceipt(backup + ".update-receipt.json");
            if (receipt.Count == 0) receipt = InstalledInventory(root);
            RemoveAddedFiles(root, backup, receipt, say);
            CopyTree(backup, root, true, null);
            var now = ReadJson<DeliveryManifest>(DeliveryFilePath(root)) ?? throw new InvalidDataException("Missing restored delivery manifest.");
            say(UpdaterText.Bilingual("RollbackDone", "DONE") + ": installed version is now " + now.Release + ".");
            Relaunch(root, options, say);
            return 0;
        }

        private static void CopyTree(string source, string destination, bool excludeUserData, Action<string>? beforeFile)
        {
            CreateDirectory(destination);
            string sourceRoot = NormalizeForCompare(source);
            foreach (string directory in GetDirectories(source))
            {
                string relative = RelativeTo(sourceRoot, directory);
                if (excludeUserData && IsProtectedRoot(relative)) continue;
                if ((File.GetAttributes(Prefix(directory)) & FileAttributes.ReparsePoint) != 0) continue;
                CreateDirectory(Combine(destination, relative));
                CopyTree(directory, Combine(destination, relative), excludeUserData, beforeFile);
            }
            foreach (string file in GetFiles(source))
            {
                string relative = RelativeTo(sourceRoot, file);
                if (excludeUserData && (IsProtectedRoot(relative) || Path.GetFileName(relative).EndsWith(".log", StringComparison.OrdinalIgnoreCase))) continue;
                if ((File.GetAttributes(Prefix(file)) & FileAttributes.ReparsePoint) != 0) continue;
                beforeFile?.Invoke(relative);
                string target = Combine(destination, relative);
                CreateDirectory(Path.GetDirectoryName(target));
                // A carried read-only file can already be the exact backup copy.
                if (ExistsFile(target) && (File.GetAttributes(Prefix(target)) & FileAttributes.ReadOnly) != 0
                    && (File.GetAttributes(Prefix(file)) & FileAttributes.ReadOnly) != 0
                    && File.GetLastWriteTimeUtc(Prefix(target)) == File.GetLastWriteTimeUtc(Prefix(file)) && HashFile(target) == HashFile(file)) continue;
                RetryLocked(() => File.Copy(Prefix(file), Prefix(target), true));
                RetryLocked(() => File.SetLastWriteTimeUtc(Prefix(target), File.GetLastWriteTimeUtc(Prefix(file))));
            }
        }

        private static void CopyPackage(string package, string root, IEnumerable<string> verified, Action<string>? beforeFile)
        {
            foreach (string relative in verified)
            {
                string file = Combine(package, relative);
                if (IsProtectedRoot(relative)) continue;
                string target = OwnedPath(root, relative);
                CreateDirectory(Path.GetDirectoryName(target));
                RetryLocked(() => File.Copy(Prefix(file), Prefix(target), true));
                if (beforeFile != null) RetryLocked(() => beforeFile(relative));
            }
        }

        private static string OwnedPath(string root, string relative)
        {
            if (!IsSafeRelativePath(relative) || IsProtectedRoot(relative))
                throw new InvalidOperationException("Unsafe or protected package path: " + relative);
            return CheckedPath(root, relative);
        }

        private static string CheckedPath(string root, string relative)
        {
            string boundary = NormalizeForCompare(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string path = Combine(root, relative);
            if (!NormalizeForCompare(path).StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Package path leaves install root: " + relative);
            for (string? probe = path; probe != null && IsWithin(probe, NormalizeForCompare(root)); probe = Path.GetDirectoryName(probe))
                if (ExistsAny(probe) && (File.GetAttributes(Prefix(probe)) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Reparse point in package path: " + relative);
            return path;
        }
        private static string[] GetFilesRecursive(string root)
        {
            var files = new List<string>();
            var pending = new Stack<string>(); pending.Push(root);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                foreach (string dir in GetDirectories(current))
                {
                    if ((File.GetAttributes(Prefix(dir)) & FileAttributes.ReparsePoint) == 0) pending.Push(dir);
                }
                files.AddRange(GetFiles(current));
            }
            return files.ToArray();
        }
    }

    internal static class UpdaterFileStaging
    {
        internal static string CopyTo(string source, string directory, string? fileName = null)
        {
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, fileName ?? Path.GetFileName(source));
            UpdaterEngine.RetryLocked(() => File.Copy(source, target, true));
            string config = source + ".config";
            if (File.Exists(config)) UpdaterEngine.RetryLocked(() => File.Copy(config, target + ".config", true));
            return target;
        }
    }
}
