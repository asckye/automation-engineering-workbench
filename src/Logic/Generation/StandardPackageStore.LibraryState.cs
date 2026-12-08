using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace TiaMcp.Logic.Generation
{
    public sealed partial class StandardPackageStore
    {
        private string StatePath => Path.Combine(UserRoot, "library-state.json");
        private static string LibraryKey(StandardPackage package)
        {
            var manifest = package.Manifest;
            return manifest.Id + "@" + manifest.Version;
        }

        private sealed class LibraryState
        {
            internal readonly SortedSet<string> Disabled = new(StringComparer.Ordinal);
            internal JsonObject? Error;
            internal string? MalformedHash;
            internal bool Enabled(string key) => Error == null && !Disabled.Contains(key);
        }

        private LibraryState ReadLibraryState() => ReadLibraryState(StatePath);

        // Static so the session summary can read the switches without loading the store.
        private static LibraryState ReadLibraryState(string statePath)
        {
            var state = new LibraryState();
            try
            {
                Safe(statePath);
                if (!Attributes(statePath).HasValue) return state;
                using var stream = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                try
                {
                    var json = CanonicalJson.Parse(bytes);
                    if (json.ValueKind != JsonValueKind.Object || json.EnumerateObject().Count() != 2
                        || !json.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                        || !version.TryGetInt32(out int number) || number != 1
                        || !json.TryGetProperty("disabled", out var disabled) || disabled.ValueKind != JsonValueKind.Array)
                        throw CanonicalJson.Failure("", "state", "Expected schemaVersion 1 and a disabled array.");
                    var definitions = CanonicalJson.Parse(GenerationSchemas.GetJson("common")).GetProperty("$defs");
                    foreach (var item in disabled.EnumerateArray())
                    {
                        string? key = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                        var parts = key?.Split('@');
                        if (parts == null || parts.Length != 2 || !Valid("id", parts[0]) || !Valid("semver", parts[1]) || !state.Disabled.Add(key!))
                            throw CanonicalJson.Failure("/disabled", "state", "Expected distinct packageId@version entries.");
                    }
                    bool Valid(string name, string value) => GenerationSchemas.ValidateSchema(definitions.GetProperty(name),
                        JsonSerializer.SerializeToElement(value), "common.schema.json").Count == 0;
                }
                catch (GenerationValidationException ex)
                {
                    state.Disabled.Clear();
                    state.MalformedHash = CanonicalJson.HashBytes(bytes);
                    state.Error = StateError(statePath, ex.Message);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                state.Error = StateError(statePath, ex.Message);
            }
            return state;
        }

        private static JsonObject StateError(string statePath, string message) => new JsonObject { ["path"] = statePath, ["message"] = message };

        private JsonObject SwitchLibrary(string action, string packageId, string version, bool dryRun, string expectedPlanHash)
        {
            var package = Find(packageId, version).Package;
            if (!IsComponentLibrary(package)) throw new ArgumentException("Only component libraries have an AI switch.", nameof(packageId));
            var state = ReadLibraryState();
            string key = LibraryKey(package);
            bool enabled = state.Enabled(key);
            var plan = new JsonObject { ["action"] = action, ["packageId"] = packageId, ["version"] = version,
                ["contentHash"] = package.ContentHash, ["enabledForAi"] = enabled };
            var result = Summary(package);
            if (state.Error != null)
            {
                if (state.MalformedHash == null) throw new IOException((string?)state.Error["message"]);
                // Recovery keeps other installed libraries disabled and binds the preview to what will be replaced.
                state.Disabled.UnionWith(Inventory().Where(e => IsComponentLibrary(e.Package)).Select(e => LibraryKey(e.Package)));
                plan["malformedHash"] = state.MalformedHash;
                plan["disabled"] = DisabledKeys(state);
                if (dryRun) result["stateError"] = state.Error;
            }
            string hash = CanonicalJson.Hash(CanonicalJson.Parse(plan.ToJsonString()));
            RequirePlan(dryRun, expectedPlanHash, hash);
            result["action"] = action;
            result["targetPath"] = StatePath;
            result["dryRun"] = dryRun;
            result["executed"] = !dryRun;
            result["planHash"] = hash;
            if (!dryRun)
            {
                enabled = action == "enable";
                if (enabled) state.Disabled.Remove(key);
                else state.Disabled.Add(key);
                WriteLibraryState(state);
            }
            else result["nextStep"] = PackageNextStep;
            result["enabledForAi"] = enabled;
            return result;
        }

        private bool PublishOrRemoveLibrary(StandardPackage package, string target, Entry? entryToRemove)
        {
            var state = ReadLibraryState();
            if (state.Error != null && state.MalformedHash == null) throw new IOException((string?)state.Error["message"]);
            if (entryToRemove == null) Publish(package, target);
            else Remove(entryToRemove);
            if (state.Disabled.Remove(LibraryKey(package))) WriteLibraryState(state);
            return true;
        }

        private static JsonArray DisabledKeys(LibraryState state) =>
            new JsonArray(state.Disabled.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());

        private void WriteLibraryState(LibraryState state)
        {
            string temp = Path.Combine(UserRoot, ".library-state-" + Guid.NewGuid().ToString("N") + ".tmp");
            Safe(StatePath);
            Safe(temp);
            var json = new JsonObject { ["schemaVersion"] = 1, ["disabled"] = DisabledKeys(state) };
            byte[] bytes = CanonicalJson.Encode(CanonicalJson.Parse(json.ToJsonString()));
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output)
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                Safe(StatePath);
                Safe(temp);
                if (File.Exists(StatePath)) File.Replace(temp, StatePath, null);
                else File.Move(temp, StatePath);
            }
            finally { Safe(temp); File.Delete(temp); }
        }

        // Separate host processes can update different switches in the same state file.
        private T WithLibraryStateLock<T>(bool execute, Func<T> operation)
        {
            if (!execute) return operation();
            string path = Path.DirectorySeparatorChar == '\\' ? StatePath.ToUpperInvariant() : StatePath;
            using var mutex = new Mutex(false, "TiaMcpLibraryState-" + CanonicalJson.HashBytes(Encoding.UTF8.GetBytes(path)));
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("Timed out waiting to update component library state.");
            }
            catch (AbandonedMutexException) { /* swallow(cleanup): ownership transferred from the terminated writer. The operation reloads the state. */ }
            try { return operation(); }
            finally { mutex.ReleaseMutex(); }
        }
    }
}
