using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaOpenness.Core.Environment
{
    // Each Openness registration identifies one executable by its path, UTC modification time and Base64 SHA-256.
    public sealed class AllowListEntry
    {
        public string? Path { get; set; }
        public string? DateModified { get; set; }
        public string? FileHash { get; set; }
    }

    public static class OpennessAllowList
    {
        public const string RegistryKey = @"SOFTWARE\Siemens\Automation\Openness\AllowList";
        private const string V16Whitelist = @"SOFTWARE\Siemens\Automation\Openness\16.0\Whitelist";

        // The keys that can hold registrations of one application: AllowList for every release, plus 16.0\Whitelist for
        // the V16 worker (recorded on a real V16 machine, Issue #16).
        internal static IEnumerable<string> ApplicationKeys(string application)
        {
            yield return RegistryKey + "\\" + application;
            if (application == EnvironmentBundleFiles.WorkerExecutable("16")) yield return V16Whitelist + "\\" + application;
        }

        // The root an application key belongs to, as the evidence names it: "AllowList" or "16.0\Whitelist".
        internal static string RootName(string applicationKey)
        {
            const string openness = @"SOFTWARE\Siemens\Automation\Openness\";
            return applicationKey.Substring(openness.Length, applicationKey.LastIndexOf('\\') - openness.Length);
        }

        // TIA can keep several identities for the same executable under one key, e.g. Entry and Entry (1) after an update.
        internal static IEnumerable<AllowListEntry> ReadEntries(string applicationKey, Func<string, string[]> subKeys, Func<string, AllowListEntry?> read)
        {
            foreach (string child in subKeys(applicationKey))
            {
                if (!Regex.IsMatch(child, @"\AEntry(?: \([1-9][0-9]*\))?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                var entry = read(applicationKey + "\\" + child);
                if (entry != null) yield return entry;
            }
        }

        public static AllowListEntry Expected(string fullPath, DateTime lastWriteUtc, byte[] sha256)
        {
            if (lastWriteUtc.Kind != DateTimeKind.Utc) throw new ArgumentException("The modification time must be UTC.", nameof(lastWriteUtc));
            return new AllowListEntry
            {
                Path = fullPath,
                DateModified = lastWriteUtc.ToString("yyyy/MM/dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                FileHash = Convert.ToBase64String(sha256),
            };
        }

        // One value for the three that TIA Portal compares. A hash, so that it can be stored without the path.
        public static string Fingerprint(AllowListEntry entry)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            string text = (entry.Path ?? "").ToUpperInvariant() + "\n" + entry.DateModified + "\n" + entry.FileHash;
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        // "match", "missing", or the first differing value: "path", "date", "hash".
        public static string Compare(AllowListEntry expected, AllowListEntry? actual)
        {
            if (actual == null) return "missing";
            if (!string.Equals(expected.Path, actual.Path, StringComparison.OrdinalIgnoreCase)) return "path";
            if (!string.Equals(expected.DateModified, actual.DateModified, StringComparison.Ordinal)) return "date";
            if (!string.Equals(expected.FileHash, actual.FileHash, StringComparison.Ordinal)) return "hash";
            return "match";
        }

        public static string AdministratorSteps(IEnumerable<KeyValuePair<string, AllowListEntry>> entries)
        {
            var unversioned = entries.Where(entry => entry.Key != EnvironmentBundleFiles.WorkerExecutable("16")).ToArray();
            var text = new StringBuilder();
            text.AppendLine("To register the current worker, verify its path in the TIA Portal Openness dialog and choose 'Yes to all'. " +
                "Any rebuilt or updated worker needs new values.");
            if (unversioned.Length == 0) return text.ToString().TrimEnd();
            text.AppendLine("For the workers listed below, an administrator can alternatively import these AllowList values:");
            text.AppendLine("Windows Registry Editor Version 5.00");
            foreach (var entry in unversioned)
            {
                text.AppendLine();
                text.AppendLine("[HKEY_LOCAL_MACHINE\\" + RegistryKey + "\\" + entry.Key + "\\Entry]");
                text.AppendLine("\"Path\"=\"" + (entry.Value.Path ?? "").Replace("\\", "\\\\") + "\"");
                text.AppendLine("\"DateModified\"=\"" + entry.Value.DateModified + "\"");
                text.AppendLine("\"FileHash\"=\"" + entry.Value.FileHash + "\"");
            }
            return text.ToString().TrimEnd();
        }
    }
}
