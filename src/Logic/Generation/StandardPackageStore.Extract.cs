using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Adapters.Contracts;
using TiaMcpServer.ModelContextProtocol;

namespace TiaMcp.Logic.Generation
{
    public sealed partial class StandardPackageStore
    {
        private const string ExtractNextStep = "Repeat with the same sourceDirectory and blockNames, explicit packageId and version, " +
            "dryRun=false and expectedPlanHash set to planHash. Omit expectedProjectFile for this file operation.";
        private static readonly Regex UnsafeIdCharacters = new Regex("[^A-Za-z0-9_.-]", RegexOptions.CultureInvariant);

        // The import limits a published package must meet; tests use smaller limits.
        internal PackageLoadLimits ExtractLimits { get; set; } = new PackageLoadLimits();
        // ComponentPackage and RequireLimits refuse the selection as a whole.
        private static readonly string SelectionParameter = "blockNames";

        /// <summary>Read-only reusable-block candidate report of an export directory; no store access.</summary>
        public static JsonObject ExtractCandidates(string sourceDirectory, string packageId, string version, bool dryRun, string expectedPlanHash)
        {
            if (packageId.Length != 0 || version.Length != 0 || expectedPlanHash.Length != 0 || !dryRun)
                throw new ArgumentException("Select blockNames to preview or publish a package; without blockNames only the candidate report runs.",
                    packageId.Length != 0 ? nameof(packageId) : version.Length != 0 ? nameof(version)
                    : expectedPlanHash.Length != 0 ? nameof(expectedPlanHash) : nameof(dryRun));
            sourceDirectory = Absolute(sourceDirectory, nameof(sourceDirectory));
            Safe(sourceDirectory);
            try { return ReusableBlockExtractor.Analyze(sourceDirectory); }
            catch (AdapterPreconditionException ex) { throw new ArgumentException(ex.Message, nameof(sourceDirectory)); }
        }

        /// <summary>
        /// Packages selected pure FB/FC blocks with their closure as a component library: the original export bytes become plcDocument
        /// implementations and the package is published to the user store after a matching preview hash.
        /// </summary>
        public JsonObject Extract(string sourceDirectory, IReadOnlyList<string> blockNames, string packageId, string version, string release,
            bool dryRun, string expectedPlanHash)
        {
            if (blockNames.Count == 0) return ExtractCandidates(sourceDirectory, packageId, version, dryRun, expectedPlanHash);
            if (!dryRun && (packageId.Length == 0 || version.Length == 0))
                throw new ArgumentException("Publishing requires an explicit packageId and version.",
                    packageId.Length == 0 ? nameof(packageId) : nameof(version));
            sourceDirectory = Absolute(sourceDirectory, nameof(sourceDirectory));
            Safe(sourceDirectory);
            ReusableBlockExtractor.Scan scan;
            try { scan = ReusableBlockExtractor.Read(sourceDirectory); }
            catch (AdapterPreconditionException ex) { throw new ArgumentException(ex.Message, nameof(sourceDirectory)); }
            var selection = scan.Select(blockNames);
            var reasons = selection.Refused.Select(r => "\"" + r.Name + "\": " + r.Reason + ".")
                .Concat(selection.Impure.Select(m => m.AdditionalDeclarationLine != 0 ? m.Name + ": " + m.MultipleBlocks
                    : m.Name + " (" + m.Id + ") couples to global data or addresses or was not read completely."))
                .Concat(selection.Missing.Select(m => "\"" + m.Name + "\" needed by " + m.From + " is missing: " + m.Reason + "."))
                .ToArray();
            if (reasons.Length != 0)
                throw new ArgumentException("The selection cannot become a component library: " + string.Join(" ", reasons)
                    + " Inspect the candidate report (blockNames empty) for couplings and the closure.", nameof(blockNames));
            if (packageId.Length == 0) packageId = "components." + SafeId(selection.Blocks[0].Name);
            if (version.Length == 0) version = "1.0.0";
            RequireIdentity(packageId, version);
            var package = ComponentPackage(selection, scan, packageId, version, release, ExtractLimits);
            var index = LibraryInterfaceIndexer.Index(package);
            StandardPackageLoader.ValidatePath(packageId + "/" + version);
            string target = Path.Combine(UserRoot, packageId, version);
            Safe(target);
            if (Inventory().Any(e => e.Package.Manifest.Id == packageId && e.Package.Manifest.Version == version) || File.Exists(target)
                || Directory.Exists(target)) throw new ArgumentException("Package id/version already exists; use a new identity.", nameof(packageId));
            var plan = new JsonObject { ["action"] = "extract",
                ["target"] = new JsonObject { ["store"] = "user", ["path"] = packageId + "/" + version }, ["contentHash"] = package.ContentHash };
            string hash = CanonicalJson.Hash(CanonicalJson.Parse(plan.ToJsonString()));
            var result = Summary(package);
            result["action"] = "extract"; result["targetPath"] = target; result["dryRun"] = dryRun; result["executed"] = false;
            result["planHash"] = hash;
            result["blocks"] = new JsonArray(selection.Blocks.Select(b => (JsonNode)JsonValue.Create(b.Name)!).ToArray());
            result["sources"] = JsonNode.Parse(package.Documents["sources.json"].GetRawText())!["files"]!.DeepClone();
            result["cards"] = new JsonArray(index.Cards.Select(c => (JsonNode)c.Json.DeepClone()).ToArray());
            result["indexErrors"] = IndexErrors(index.Errors);
            result["warnings"] = new JsonArray(index.Cards.SelectMany(c => (c.Json["warnings"] as JsonArray ?? new JsonArray())
                .Select(w => (JsonNode)JsonValue.Create(c.Name + ": " + (string?)w)!)).ToArray());
            var emptyCards = index.Cards.Where(EmptyCard).Select(c => c.Name).ToArray();
            result["emptyCards"] = new JsonArray(emptyCards.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
            result["nativeAcceptance"] = "NOT RUN";
            RequirePlan(dryRun, expectedPlanHash, hash);
            if (dryRun)
            {
                result["nextStep"] = ExtractNextStep;
                return result;
            }
            if (index.Errors.Count != 0)
                throw new ArgumentException("The package cannot be published while library types cannot be indexed: "
                    + string.Join(" ", index.Errors.Select(e => e.Message)), nameof(blockNames));
            if (emptyCards.Length != 0)
                throw new ArgumentException("The package cannot be published while interface cards list no pins or static members read "
                    + "from the source: " + string.Join(", ", emptyCards) + ". Export them again with their interface or select other blocks.",
                    nameof(blockNames));
            WithLibraryStateLock(true, () => PublishOrRemoveLibrary(package, target, null));
            result["executed"] = true;
            return result;
        }

        // Extracted types declare no interface, so their cards list the pins read from the source. A card is empty when its interface does
        // not come from the source, or when the card lists no in, out, inOut or (UDT) static pin and no return and the parsed source has no
        // static member either: the card omits FB statics and multi-instances, which still make a block usable through its instance DB.
        private static bool EmptyCard(LibraryCard card) =>
            (string?)card.Json["interfaceSource"] != "source" || (card.Json["interface"] is not JsonObject { Count: > 0 }
            && card.Document?.Members.Any(m => m.Section == "Static") != true);

        private static void RequireIdentity(string packageId, string version)
        {
            var definitions = CanonicalJson.Parse(GenerationSchemas.GetJson("common")).GetProperty("$defs");
            bool Valid(string name, string value) => GenerationSchemas.ValidateSchema(definitions.GetProperty(name),
                JsonSerializer.SerializeToElement(value), "common.schema.json").Count == 0;
            if (!Valid("id", packageId)) throw new ArgumentException("packageId must match ^[A-Za-z0-9][A-Za-z0-9_.-]*$.", nameof(packageId));
            if (!Valid("semver", version)) throw new ArgumentException("version must be an exact SemVer version.", nameof(version));
        }

        // In-memory package: exported bytes unchanged under plc/, library.json with plcDocument types and sources.json with relative names
        // and hashes.
        private static StandardPackage ComponentPackage(ReusableBlockExtractor.Selection selection, ReusableBlockExtractor.Scan scan,
            string packageId, string version, string release, PackageLoadLimits limits)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            // Package names are unique ignoring case; the source that claimed a name is kept to name both files in a refusal.
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void AddFile(string path, string source, byte[] bytes)
            {
                if (owners.TryGetValue(path, out var other))
                    throw new ArgumentException("The exports " + other + " and " + source + " would both be packaged as " + path
                        + "; rename one of them.", SelectionParameter);
                owners.Add(path, source);
                files.Add(path, bytes);
            }
            var typeIds = new Dictionary<ReusableBlockExtractor.Member, string>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in selection.Members)
            {
                string prefix = member.Kind == "PlcStruct" ? "udt" : member.Kind.ToLowerInvariant();
                string id = prefix + "." + SafeId(member.Name), unique = id;
                for (int i = 2; !used.Add(unique); i++) unique = id + "-" + i;
                typeIds[member] = unique;
            }
            var sources = new JsonArray();
            var types = new JsonArray();
            foreach (var member in selection.Members)
            {
                // A text PLC data type source (.udt) is SCL; the package keeps its bytes under a .scl name a plcDocument accepts.
                string path = "plc/" + member.Id + (member.Id.EndsWith(".udt", StringComparison.OrdinalIgnoreCase) ? ".scl" : "");
                AddFile(path, member.Id, member.Bytes);
                sources.Add(new JsonObject { ["source"] = member.Id, ["path"] = path, ["sha256"] = CanonicalJson.HashBytes(member.Bytes) });
                // Only an .s7dcl source has a companion .s7res; the extractor read both once.
                if (member.Resources != null)
                {
                    string resourceSource = Path.ChangeExtension(member.Id, ".s7res");
                    string resourcePath = Path.ChangeExtension(path, ".s7res");
                    AddFile(resourcePath, resourceSource, member.Resources);
                    sources.Add(new JsonObject { ["source"] = resourceSource, ["path"] = resourcePath,
                        ["sha256"] = CanonicalJson.HashBytes(member.Resources) });
                }
                var type = new JsonObject { ["id"] = typeIds[member], ["kind"] = member.Kind == "PlcStruct" ? "UDT" : member.Kind,
                    ["version"] = version, ["interface"] = new JsonObject(),
                    ["implementations"] = new JsonArray(new JsonObject { ["releases"] = new JsonArray(release), ["kind"] = "plcDocument",
                        ["files"] = new JsonArray(path) }) };
                var requires = Requires(member, scan).Where(typeIds.ContainsKey).Select(m => typeIds[m]).Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
                if (requires.Length != 0) type["requires"] = new JsonArray(requires.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
                types.Add(type);
            }
            Add(files, "library.json", new JsonObject { ["types"] = types, ["libraries"] = new JsonArray() });
            Add(files, "sources.json", new JsonObject { ["format"] = "tiamcp.component-extract/1", ["tool"] = "ExtractComponentLibrary",
                ["files"] = sources });
            var manifest = new JsonObject
            {
                ["schemaVersion"] = 1, ["kind"] = "componentLibrary", ["id"] = packageId, ["version"] = version,
                ["title"] = new JsonObject { ["en-US"] = packageId }, ["license"] = "Proprietary",
                ["targets"] = new JsonObject { ["releases"] = new JsonArray(release), ["plcFamilies"] = new JsonArray("S7-1200", "S7-1500"),
                    ["hmi"] = new JsonArray() },
                ["requires"] = new JsonObject { ["framework"] = "^1", ["optionalProducts"] = new JsonArray() },
                ["languages"] = new JsonObject { ["required"] = new JsonArray("en-US"), ["default"] = "en-US" },
                ["parts"] = new JsonObject { ["library"] = "library.json" },
                ["files"] = new JsonArray(files.OrderBy(f => f.Key, StringComparer.Ordinal)
                    .Select(f => (JsonNode)new JsonObject { ["path"] = f.Key, ["sha256"] = CanonicalJson.HashBytes(f.Value) }).ToArray())
            };
            Add(files, "package.json", manifest);
            RequireLimits(files, limits);
            var package = StandardPackageLoader.Finish(files);
            using var zip = new MemoryStream();
            package.WriteCanonicalZip(zip);
            if (zip.Length > limits.MaximumArchiveBytes)
                throw new ArgumentException("The package zip would be " + zip.Length + " bytes; the package limit is " + limits.MaximumArchiveBytes
                    + " bytes. Select fewer blocks.", SelectionParameter);
            return package;

            static void Add(Dictionary<string, byte[]> files, string name, JsonObject value)
                => files.Add(name, CanonicalJson.Encode(CanonicalJson.Parse(value.ToJsonString())));
        }

        // The import limits of ManageStandardPackage: file count, file size and total size.
        private static void RequireLimits(Dictionary<string, byte[]> files, PackageLoadLimits limits)
        {
            if (files.Count > limits.MaximumFiles)
                throw new ArgumentException("The package would hold " + files.Count + " files; the package limit is " + limits.MaximumFiles
                    + ". Select fewer blocks.", SelectionParameter);
            foreach (var file in files.Where(f => f.Value.LongLength > limits.MaximumFileBytes))
                throw new ArgumentException("The package file " + file.Key + " has " + file.Value.LongLength + " bytes; the package limit is "
                    + limits.MaximumFileBytes + " bytes per file.", SelectionParameter);
            long total = files.Sum(f => f.Value.LongLength);
            if (total > limits.MaximumTotalBytes)
                throw new ArgumentException("The package would hold " + total + " bytes; the package limit is " + limits.MaximumTotalBytes
                    + " bytes. Select fewer blocks.", SelectionParameter);
        }

        // Direct members a block or data type uses: called blocks, multi-instance types and PLC data types of the interface.
        private static IEnumerable<ReusableBlockExtractor.Member> Requires(ReusableBlockExtractor.Member member, ReusableBlockExtractor.Scan scan)
        {
            foreach (string name in member.Entry.Calls.Select(c => c.Name).Concat(member.Types))
                if (name.Length != 0 && scan.ByName.TryGetValue(name, out var found) && found.Length == 1 && found[0] != member)
                    yield return found[0];
        }

        private static string SafeId(string name)
        {
            string id = UnsafeIdCharacters.Replace(name, "_");
            return id.Length == 0 || !char.IsLetterOrDigit(id[0]) || id[0] > 127 ? "x" + id : id;
        }
    }
}
