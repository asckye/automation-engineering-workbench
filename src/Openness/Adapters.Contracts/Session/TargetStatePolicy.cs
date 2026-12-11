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
        // Set for a target that cannot be backed up (know-how protected, inconsistent, V14 SP1 SCL interface-only); its dates are still read.
        public string? BlockedReason { get; }

        internal static TargetState TagTable(string name, string group, DateTime modifiedTimeStamp) =>
            new TargetState("TagTable", name, group, modifiedTimeStamp, fingerprintStatus: "not-applicable");

        internal static TargetState Blocked(string kind, string name, string group, string reason, DateTime? modifiedDate = null,
            DateTime? interfaceModifiedDate = null, DateTime? codeModifiedDate = null) =>
            new TargetState(kind, name, group, modifiedDate, interfaceModifiedDate, codeModifiedDate, fingerprintStatus: "not-read-blocked",
                blockedReason: reason);

        internal TargetState(string kind, string name, string group, DateTime? modifiedDate, DateTime? interfaceModifiedDate = null,
            DateTime? codeModifiedDate = null, string? fingerprint = null, string fingerprintStatus = "unsupported-release",
            string? blockedReason = null)
        {
            Kind = kind;
            Name = name;
            Group = group;
            ModifiedDate = modifiedDate;
            InterfaceModifiedDate = interfaceModifiedDate;
            CodeModifiedDate = codeModifiedDate;
            Fingerprint = fingerprint;
            FingerprintStatus = fingerprintStatus;
            BlockedReason = blockedReason;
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
            Identity(state) + (state.Fingerprint == null ? "D" + Dates(state) : "F" + Field(state.Fingerprint))
            + (state.BlockedReason == null ? "" : "B" + Field(state.BlockedReason))));

        internal static string PlanHash(string release, string projectFile, string operation, string softwarePath, string unitName,
            string group, bool overwrite, string[]? swImportOptions, string[]? importOptions, string inputSha256, TargetState[] states)
            => ArgumentsDigest(release, projectFile, operation, softwarePath, unitName, group, overwrite, swImportOptions, importOptions, inputSha256)
                + StateDigest(states);

        // The first half of a plan hash: the call's arguments and input bytes.
        public static string ArgumentsDigest(string release, string projectFile, string operation, string softwarePath, string unitName,
            string group, bool overwrite, string[]? swImportOptions, string[]? importOptions, string inputSha256)
            => Digest(Fields(new[] { "single-import-v1", release, projectFile, operation, softwarePath, unitName, group,
                overwrite ? "Override" : "None", Fields(swImportOptions ?? Array.Empty<string>()), Fields(importOptions ?? Array.Empty<string>()),
                inputSha256 })).Substring(0, 32);

        // The second half of a plan hash: the replaced targets.
        internal static string StateDigest(IEnumerable<TargetState> states) => Digest(Canonical(states)).Substring(0, 32);

        // A generated artifact that replaces an existing object is admitted only with a preview hash whose target half still matches;
        // the host compares the argument half before dispatch.
        internal static void RequireArtifactPlan(string expectedPlanHash, TargetState[] states)
        {
            if (expectedPlanHash.Length == 0)
            {
                if (states.Length != 0) throw PreviewRequired();
                return;
            }
            if (Mismatch(expectedPlanHash, expectedPlanHash.Substring(0, Math.Min(32, expectedPlanHash.Length)) + StateDigest(states))
                is string reason) throw Stale(reason);
        }

        public static string? Mismatch(string expected, string actual)
        {
            if (expected == actual) return null;
            if (expected.Length != 64 || !expected.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return "arguments-or-target";
            return string.CompareOrdinal(expected, 0, actual, 0, 32) == 0 ? "target-changed" : "arguments-or-target";
        }

        public static AdapterPreconditionException Stale(string reason) =>
            AdapterPreconditionException.Failed("The reviewed import plan changed. Preview the import again.", reason, "expectedPlanHash");

        // The dates of a target that cannot be backed up could not be read, so no plan can be issued or checked for it.
        public static AdapterPreconditionException Unreadable(Exception cause) => AdapterPreconditionException.Failed(
            "The state of a replacement target could not be read (" + cause.GetType().Name + "). Overwrite is refused; no plan hash was issued.",
            "target-state-unreadable", "expectedPlanHash");

        // A replacing apply is compared with a dryRun preview of the same call, with approval on or off.
        public static AdapterPreconditionException PreviewRequired() => new AdapterPreconditionException(
            "overwrite requires the planHash of a dryRun preview of the same call.", "expectedPlanHash");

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
                if (left.BlockedReason != right.BlockedReason
                    || (left.Fingerprint != null && right.Fingerprint != null ? left.Fingerprint != right.Fingerprint : Dates(left) != Dates(right)))
                    throw Stale("target-changed");
            }
            if (after.MoveNext()) throw Stale("target-changed");
        }
    }
}
