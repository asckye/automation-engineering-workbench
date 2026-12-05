using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TiaMcp.Adapters.Contracts
{
    internal sealed class TargetState
    {
        public string Kind { get; }
        public string Name { get; }
        public string Group { get; }
        public DateTime? ModifiedDate { get; }
        public DateTime? InterfaceModifiedDate { get; }
        public DateTime? CodeModifiedDate { get; }
        public string? Fingerprint { get; }
        public string FingerprintStatus { get; }

        internal static TargetState TagTable(string name, string group, DateTime modifiedTimeStamp) =>
            new TargetState("TagTable", name, group, modifiedTimeStamp, fingerprintStatus: "not-applicable");

        internal static TargetState Blocked(string kind, string name, string group, string reason) =>
            new TargetState(kind, name, group, null, fingerprint: "blocked:" + reason, fingerprintStatus: "not-read-blocked");

        internal TargetState(string kind, string name, string group, DateTime? modifiedDate, DateTime? interfaceModifiedDate = null,
            DateTime? codeModifiedDate = null, string? fingerprint = null, string fingerprintStatus = "unsupported-release")
        {
            Kind = kind;
            Name = name;
            Group = group;
            ModifiedDate = modifiedDate;
            InterfaceModifiedDate = interfaceModifiedDate;
            CodeModifiedDate = codeModifiedDate;
            Fingerprint = fingerprint;
            FingerprintStatus = fingerprintStatus;
        }
    }

    public static class TargetStatePolicy
    {
        private static string Field(string value) => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value;
        private static string Fields(IEnumerable<string> values) => string.Concat(values.Select(Field));
        private static string Date(DateTime? value) => value.HasValue
            ? value.Value.Ticks.ToString(CultureInfo.InvariantCulture) + "/" + value.Value.Kind : "";
        private static string Dates(TargetState state) =>
            Fields(new[] { Date(state.ModifiedDate), Date(state.InterfaceModifiedDate), Date(state.CodeModifiedDate) });
        private static string Identity(TargetState state) => Fields(new[] { state.Kind, state.Group, state.Name });
        private static IEnumerable<TargetState> Ordered(IEnumerable<TargetState> states) => states.OrderBy(Identity, StringComparer.Ordinal);

        internal static IEnumerable<T> Replaced<T>(IEnumerable<T> group, Func<T, string> name, IEnumerable<string> importNames)
        {
            var names = new HashSet<string>(importNames, StringComparer.OrdinalIgnoreCase);
            return group.Where(target => names.Contains(name(target)));
        }

        private static string Digest(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }

        internal static string Fingerprint(IEnumerable<KeyValuePair<string, string>> records)
            => Digest(Fields(records.Select(record => Field(record.Key) + Field(record.Value)).OrderBy(record => record, StringComparer.Ordinal)));

        // The preview hash commits to the strongest evidence available at that read.
        internal static string Canonical(IEnumerable<TargetState> states) => Fields(Ordered(states).Select(state =>
            Identity(state) + (state.Fingerprint == null ? "D" + Dates(state) : "F" + Field(state.Fingerprint))));

        internal static string PlanHash(string release, string projectFile, string operation, string softwarePath, string unitName,
            string group, bool overwrite, string[]? swImportOptions, string[]? importOptions, string inputSha256, TargetState[] states)
        {
            string arguments = Fields(new[] { "single-import-v1", release, projectFile, operation, softwarePath, unitName, group,
                overwrite ? "Override" : "None", Fields(swImportOptions ?? Array.Empty<string>()), Fields(importOptions ?? Array.Empty<string>()),
                inputSha256 });
            return Digest(arguments).Substring(0, 32) + Digest(Canonical(states)).Substring(0, 32);
        }

        public static string? Mismatch(string expected, string actual)
        {
            if (expected == actual) return null;
            if (expected.Length != 64 || !expected.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return "arguments-or-target";
            return string.CompareOrdinal(expected, 0, actual, 0, 32) == 0 ? "target-changed" : "arguments-or-target";
        }

        internal static AdapterPreconditionException Stale(string reason) =>
            AdapterPreconditionException.Failed("The reviewed import plan changed. Preview the import again.", reason, "expectedPlanHash");

        // Both snapshots are available across the recovery export, so either side can fall back to exact dates.
        internal static void RequireSame(IEnumerable<TargetState> admitted, IEnumerable<TargetState> current)
        {
            using var before = Ordered(admitted).GetEnumerator();
            using var after = Ordered(current).GetEnumerator();
            while (before.MoveNext())
            {
                if (!after.MoveNext() || Identity(before.Current) != Identity(after.Current)) throw Stale("target-changed");
                var left = before.Current;
                var right = after.Current;
                if (left.Fingerprint != null && right.Fingerprint != null ? left.Fingerprint != right.Fingerprint : Dates(left) != Dates(right))
                    throw Stale("target-changed");
            }
            if (after.MoveNext()) throw Stale("target-changed");
        }
    }
}
