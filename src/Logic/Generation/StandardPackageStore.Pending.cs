using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Generation
{
    // The operator's pick list of library blocks ("lib:<packageId>/<name>"). Only the workbench writes it, in process;
    // every host reads it fresh for GetSessionState.
    public sealed partial class StandardPackageStore
    {
        public const int MaximumPending = 16;
        private const int MaximumPendingNameLength = 128;
        private const int MaximumPendingReferenceBytes = 256;
        private const int MaximumPendingSessionBytes = 512;
        private const int MaximumStateBytes = 64 * 1024;
        private const string PendingPrefix = "lib:";
        private static readonly Lazy<JsonElement> CommonDefinitions =
            new(() => CanonicalJson.Parse(GenerationSchemas.GetJson("common")).GetProperty("$defs"));

        private static bool ValidCommon(string name, string value) => GenerationSchemas.ValidateSchema(CommonDefinitions.Value.GetProperty(name),
            JsonSerializer.SerializeToElement(value), "common.schema.json").Count == 0;

        private static string? PendingReferenceError(string reference)
        {
            int slash = reference.IndexOf('/');
            if (!reference.StartsWith(PendingPrefix, StringComparison.Ordinal) || slash < 0)
                return "Expected lib:<packageId>/<name>.";
            string id = reference.Substring(PendingPrefix.Length, slash - PendingPrefix.Length);
            string name = reference.Substring(slash + 1);
            if (!ValidCommon("id", id)) return "The package id is not valid.";
            if (name.Length == 0 || name.Length > MaximumPendingNameLength || name.IndexOf('/') >= 0 || name.Any(char.IsControl))
                return "The block name must have 1-" + MaximumPendingNameLength + " characters without '/' or control characters.";
            if (Encoding.UTF8.GetByteCount(reference) > MaximumPendingReferenceBytes)
                return "The reference exceeds " + MaximumPendingReferenceBytes + " UTF-8 bytes.";
            return null;
        }

        private static string PendingPackageId(string reference) =>
            reference.Substring(PendingPrefix.Length, reference.IndexOf('/') - PendingPrefix.Length);

        // pending[]: ref and available (its package is an enabled component library, as GetSessionState applies it).
        public JsonObject ReadPending()
        {
            var before = ReadLibraryState();
            var entries = Inventory();
            return PendingResult(ReadLibraryState(), entries, before);
        }

        public JsonObject AddPending(string reference)
        {
            string text = reference ?? "";
            if (PendingReferenceError(text) is string error) throw new ArgumentException(error, nameof(reference));
            string id = PendingPackageId(text);
            return UpdatePending(state =>
            {
                if (state.Pending.Contains(text, StringComparer.Ordinal)) return false;
                // Checked under the lock, so a removal (which holds it too) cannot leave a pick of a block that is gone.
                if (!Inventory().Where(e => IsComponentLibrary(e.Package) && e.Package.Manifest.Id == id)
                    .Any(e => LibraryInterfaceIndexer.Index(e.Package).Cards.Any(c => c.Reference == text)))
                    throw new ArgumentException(text + " is not a block of an installed component library.", nameof(reference));
                if (state.Pending.Count >= MaximumPending)
                    throw new InvalidOperationException("The pick list holds at most " + MaximumPending + " blocks; remove one first.");
                state.Pending.Add(text);
                return true;
            });
        }

        public JsonObject RemovePending(string reference) => UpdatePending(state => state.Pending.Remove(reference ?? ""));

        public JsonObject ClearPending() => UpdatePending(state =>
        {
            bool changed = state.Pending.Count > 0;
            state.Pending.Clear();
            return changed;
        });

        private JsonObject UpdatePending(Func<LibraryState, bool> change)
        {
            var before = ReadLibraryState();
            var entries = Inventory();
            var state = WithLibraryStateLock(true, () =>
            {
                var current = ReadLibraryState();
                // A malformed file is recovered through the AI switch (ManageStandardPackage), which drops the picks.
                if (current.Error != null) throw new IOException((string?)current.Error["message"]);
                if (change(current)) WriteLibraryState(current);
                return current;
            });
            return PendingResult(state, entries, before);
        }

        // The switches are read around the walk of entries (see AroundWalk); before only narrows availability, it is never written.
        private static JsonObject PendingResult(LibraryState state, Entry[] entries, LibraryState before)
        {
            var enabled = new HashSet<string>(StringComparer.Ordinal);
            if (state.Pending.Count > 0)
                enabled.UnionWith(entries.Where(e => IsComponentLibrary(e.Package) && state.Enabled(LibraryKey(e.Package))
                    && before.Enabled(LibraryKey(e.Package)))
                    .Select(e => e.Package.Manifest.Id));
            var result = new JsonObject { ["pending"] = new JsonArray(state.Pending.Select(r => (JsonNode)new JsonObject {
                ["ref"] = r, ["available"] = enabled.Contains(PendingPackageId(r)) }).ToArray()) };
            if (state.Error != null) result["stateError"] = state.Error.DeepClone();
            return result;
        }

        // GetSessionState: the picks whose package is enabled for the AI, within their own byte budget. Reads the state file on
        // every call; only the enabled id set comes from the summary memo. Null without a summary or without a surviving pick.
        public static JsonObject? PendingForSession(string userRoot, IList<string>? skipped = null)
        {
            var summary = Summarize(userRoot, skipped);
            if (summary.Json == null) return null;
            var state = ReadLibraryState(Path.Combine(userRoot, "library-state.json"));
            if (state.Error != null) return null;
            var picks = state.Pending.Where(r => summary.Ids.Contains(PendingPackageId(r), StringComparer.Ordinal)).ToArray();
            if (picks.Length == 0) return null;
            for (int taken = picks.Length; ; taken--)
            {
                var result = new JsonObject { ["pending"] = new JsonArray(picks.Take(taken).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) };
                if (taken < picks.Length) result["pendingMore"] = picks.Length - taken;
                if (taken == 0 || Encoding.UTF8.GetByteCount(result.ToJsonString()) <= MaximumPendingSessionBytes) return result;
            }
        }
    }
}
