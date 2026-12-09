using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.ReleaseTool;

/// <summary>Compiler-generated names whose ordinals change when unrelated code moves.</summary>
internal static class CompilerNames
{
    internal static string Normalize(string value)
    {
        value = Regex.Replace(value, @"<>c__DisplayClass\d+_(\d+)", "<>c__DisplayClass#_$1");
        // A generic method's static lambda cache class carries the method ordinal; the generic arity stays.
        value = Regex.Replace(value, @"<>c__\d+(?=`)", "<>c__#");
        value = Regex.Replace(value, @"(?<=>)b__\d+_(\d+)", "b__#_$1");
        value = Regex.Replace(value, @"(?<=>)d__\d+", "d__#");
        value = Regex.Replace(value, @"<>9__\d+_(\d+)", "<>9__#_$1");
        value = Regex.Replace(value, @"(?<=>)(g__[^|]+\|)\d+_(\d+)", "$1#_$2");
        value = Regex.Replace(value, @"\bCall_[0-9a-f]{20}\b", "Call_#");
        value = Regex.Replace(value, @"__TiaMcpNativeCall_[0-9a-f]{20}\b", "__TiaMcpNativeCall_#");
        value = Regex.Replace(value, @"<>f__AnonymousType\d+", "<>f__AnonymousType#");
        // A compiler's method-group cache owns these fields; ordinary <n> fields stay intact.
        value = Regex.Replace(value, @"(<>O::)<\d+>(__[^\s,]+)", "$1<#>$2");
        return value;
    }

    /// <summary>The weaver's "&lt;id&gt; &lt;caller&gt;@IL_&lt;offset&gt;" site string without its id and ordinals.</summary>
    internal static string NormalizeSiteString(string value) => Normalize(
        Regex.Replace(value, @"^[0-9a-f]{20}( .+@IL_[0-9a-f]+)$", "#$1"));
}

/// <summary>compare-native-coverage: proves that two native-call inventories hold the same call sites after methods move
/// between classes (ARCH-4 plan section 2). Only base callers are mapped; every other caller must match unchanged.</summary>
internal static class NativeCoverageComparison
{
    internal const string ResourceName = "TiaMcp.NativeCallCoverage.json";
    internal const int SupportedSchemaVersion = 1;

    internal const string OverloadNote = "Compiler-generated callers of same-name overloads (<M>d__#, <>c::<M>b__#_N, "
        + "<>c__DisplayClass#_N::<M>b__N) normalise to one name, so sites may move between overloads of one method undetected.";

    internal sealed record Site(string Caller, string Member, string Category, string Opcode);

    internal sealed record MethodMap(string Method, string? As);

    internal sealed record MapEntry(string From, string To, IReadOnlyList<MethodMap>? Methods);

    /// <summary>A type renamed between base and head (a nested type made top-level, or moved with its file to another owner),
    /// spelled as the inventory spells type names.</summary>
    internal sealed record TypeRename(string From, string To);

    /// <summary>The map: type renames applied to every base type name first, then caller moves.</summary>
    internal sealed record NativeMap(IReadOnlyList<TypeRename> Types, IReadOnlyList<MapEntry> Callers);

    internal sealed record Result(JsonObject Report, IReadOnlyList<string> Problems)
    {
        internal bool Passed => Problems.Count == 0;
    }

    internal static int Run(string root, Options options)
    {
        string Required(string name) => Path.GetFullPath(options.Get(name) ?? throw new ReleaseException($"-{name} is required", 64), root);
        string basePath = Required("Base"), headPath = Required("Head"), mapPath = Required("Map");
        string mapText;
        try { mapText = File.ReadAllText(mapPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ReleaseException($"Cannot read the map {mapPath}: {ex.Message}", 64);
        }
        var map = ReadMap(mapText);
        var result = Compare(ReadInventory(basePath), ReadInventory(headPath), map);
        result.Report["base"] = basePath;
        result.Report["head"] = headPath;
        result.Report["map"] = mapPath;
        if (options.Get("Report") is { } report)
        {
            var path = Path.GetFullPath(report, root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, result.Report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        }
        var totals = result.Report["totals"]!;
        Console.WriteLine($"compare-native-coverage: base {totals["base"]} sites, head {totals["head"]} sites, "
            + $"{result.Report["movedMethods"]!.AsArray().Count} moved caller pair(s), {result.Problems.Count} difference(s)");
        foreach (var category in totals["categories"]!.AsObject())
            Console.WriteLine($"  {category.Key}: base {category.Value!["base"]}, head {category.Value!["head"]}");
        foreach (var type in result.Report["typeRenames"]?.AsArray() ?? [])
            Console.WriteLine($"  type rename: {type!["from"]} -> {type["to"]}, {type["keys"]} base key(s)");
        Console.WriteLine("  note: " + OverloadNote);
        if (result.Passed) return 0;
        foreach (var problem in result.Problems.Take(50)) Console.Error.WriteLine("  " + problem);
        if (result.Problems.Count > 50) Console.Error.WriteLine($"  ... {result.Problems.Count - 50} more");
        Console.Error.WriteLine("compare-native-coverage failed: the inventories differ.");
        return 1;
    }

    /// <summary>Reads the inventory from a JSON file or from the embedded resource of an adapter DLL (metadata only; the
    /// assembly is never loaded).</summary>
    internal static JsonNode ReadInventory(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ReleaseException($"Cannot read the coverage inventory {path}: {ex.Message}");
        }
        if (bytes.Length < 2 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z') return Parse(bytes, path);
        try { return ReadEmbedded(bytes, path); }
        catch (BadImageFormatException ex) { throw new ReleaseException($"Invalid assembly {path}: {ex.Message}"); }
    }

    private static JsonNode ReadEmbedded(byte[] bytes, string path)
    {
        using var pe = new PEReader(new MemoryStream(bytes));
        if (!pe.HasMetadata) throw new ReleaseException("Not a managed assembly: " + path);
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            if (metadata.GetString(resource.Name) != ResourceName) continue;
            if (!resource.Implementation.IsNil) throw new ReleaseException($"{ResourceName} is not embedded in {path}");
            var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
            var reader = pe.GetSectionData(directory.RelativeVirtualAddress).GetReader();
            reader.Offset = checked((int)resource.Offset);
            int length = reader.ReadInt32();
            return Parse(reader.ReadBytes(length), path);
        }
        throw new ReleaseException($"No embedded {ResourceName} in {path}");
    }

    private static JsonNode Parse(byte[] bytes, string path)
    {
        try
        {
            return JsonNode.Parse(bytes) as JsonObject
                ?? throw new ReleaseException($"Invalid coverage inventory {path}: the document must be a JSON object.");
        }
        catch (JsonException ex) { throw new ReleaseException($"Invalid coverage inventory {path}: {ex.Message}"); }
    }

    /// <summary>Reads a map: either the array of caller entries, or an object {"types": [{from, to}], "callers": [entries]}
    /// whose optional types rename type names on the base side before the callers are mapped.</summary>
    internal static NativeMap ReadMap(string json)
    {
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(json); }
        catch (JsonException ex) { throw new ReleaseException($"The map is not valid JSON: {ex.Message}", 64); }
        if (parsed is JsonArray array) return new([], ReadCallers(array));
        var root = parsed as JsonObject ?? throw new ReleaseException("The map must be a JSON array of {from, to, methods} entries "
            + "or an object with types and callers.", 64);
        foreach (var property in root)
            if (property.Key is not ("types" or "callers")) throw new ReleaseException($"Unknown map field '{property.Key}'.", 64);
        var callers = root["callers"] as JsonArray ?? throw new ReleaseException("Map field 'callers' must be an array.", 64);
        var types = new List<TypeRename>();
        if (root.ContainsKey("types"))
        {
            foreach (var node in root["types"] as JsonArray ?? throw new ReleaseException("Map field 'types' must be an array.", 64))
            {
                var entry = node as JsonObject ?? throw new ReleaseException("Every type rename must be an object.", 64);
                foreach (var property in entry)
                    if (property.Key is not ("from" or "to")) throw new ReleaseException($"Unknown type rename field '{property.Key}'.", 64);
                string from = NonEmpty(entry["from"], "from"), to = NonEmpty(entry["to"], "to");
                if (from == to) throw new ReleaseException($"Type rename {from}: from and to are equal.", 64);
                if (types.Any(t => t.From == from)) throw new ReleaseException($"Type rename {from} is listed twice.", 64);
                if (types.FirstOrDefault(t => t.To == to) is { } other)
                    throw new ReleaseException($"Type renames {other.From} and {from} both rename to {to}.", 64);
                types.Add(new(from, to));
            }
            // An empty list would silently rename nothing; omit "types" instead.
            if (types.Count == 0) throw new ReleaseException("Map field 'types' is empty.", 64);
        }
        return new(types, ReadCallers(callers));
    }

    private static List<MapEntry> ReadCallers(JsonArray root)
    {
        var entries = new List<MapEntry>();
        foreach (var node in root)
        {
            var entry = node as JsonObject ?? throw new ReleaseException("Every map entry must be an object.", 64);
            foreach (var property in entry)
                if (property.Key is not ("from" or "to" or "methods"))
                    throw new ReleaseException($"Unknown map field '{property.Key}'.", 64);
            string from = NonEmpty(entry["from"], "from"), to = NonEmpty(entry["to"], "to");
            List<MethodMap>? methods = null;
            if (entry["methods"] is { } list)
            {
                methods = [];
                foreach (var item in list as JsonArray ?? throw new ReleaseException($"Map entry {from}: methods must be an array.", 64))
                {
                    if (item is JsonValue) { methods.Add(new(NonEmpty(item, "method"), null)); continue; }
                    var method = item as JsonObject ?? throw new ReleaseException($"Map entry {from}: invalid method entry.", 64);
                    foreach (var property in method)
                        if (property.Key is not ("method" or "as"))
                            throw new ReleaseException($"Unknown method field '{property.Key}' in map entry {from}.", 64);
                    methods.Add(new(NonEmpty(method["method"], "method"), method["as"] is { } alias ? NonEmpty(alias, "as") : null));
                }
                // An empty list would silently map nothing; omit "methods" to move the whole type.
                if (methods.Count == 0) throw new ReleaseException($"Map entry {from}: methods is empty.", 64);
            }
            entries.Add(new(from, to, methods));
        }
        return entries;
    }

    private static string NonEmpty(JsonNode? node, string name) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text : throw new ReleaseException($"Map field '{name}' must be a non-empty string.", 64);

    internal static IReadOnlyList<Site> Sites(JsonNode inventory, string side)
    {
        var sites = inventory["sites"] as JsonArray ?? throw new ReleaseException($"{side}: inventory has no sites array.");
        int count = inventory["count"] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number : throw new ReleaseException($"{side}: inventory has no count.");
        if (count != sites.Count) throw new ReleaseException($"{side}: count {count} does not equal the {sites.Count} listed sites.");
        string Field(JsonNode? site, string name) =>
            site is JsonObject entry && entry[name] is JsonValue field && field.TryGetValue<string>(out var text)
                ? text : throw new ReleaseException($"{side}: every site needs a string {name}.");
        return sites.Select(site => new Site(CompilerNames.Normalize(Field(site, "caller")), CompilerNames.Normalize(Field(site, "member")),
            Field(site, "category"), Field(site, "opcode"))).ToArray();
    }

    internal static Result Compare(JsonNode baseInventory, JsonNode headInventory, NativeMap nativeMap)
    {
        var map = nativeMap.Callers;
        var problems = new List<string>();
        // A different weaver or inventory format changes the sites by itself; never let that pass as a moved-site result.
        string Header(JsonNode inventory, string name) => inventory[name]?.ToJsonString() ?? "missing";
        foreach (var (side, inventory) in new[] { ("base", baseInventory), ("head", headInventory) })
            if (!(inventory["schemaVersion"] is JsonValue version && version.TryGetValue<int>(out var number) && number == SupportedSchemaVersion))
                problems.Add($"unsupported schemaVersion on {side}: {Header(inventory, "schemaVersion")} (supported: {SupportedSchemaVersion})");
        if (Header(baseInventory, "schemaVersion") != Header(headInventory, "schemaVersion"))
            problems.Add($"schemaVersion differs: base {Header(baseInventory, "schemaVersion")}, head {Header(headInventory, "schemaVersion")}");
        if (!(baseInventory["instrumenterSha256"] is JsonValue weaver && weaver.TryGetValue<string>(out var baseWeaver) && baseWeaver.Length > 0
              && headInventory["instrumenterSha256"] is JsonValue other && other.TryGetValue<string>(out var headWeaver) && headWeaver == baseWeaver))
            problems.Add($"instrumenterSha256 differs: base {Header(baseInventory, "instrumenterSha256")}, "
                + $"head {Header(headInventory, "instrumenterSha256")}; build both sides with the same -p:NativeCallWeaverPath");
        var baseSites = Sites(baseInventory, "base");
        var headSites = Sites(headInventory, "head");
        var typeRenames = RenameTypes(baseSites, headSites, nativeMap.Types, problems, out var renamedSites);
        var moved = new Dictionary<(string Old, string New), Dictionary<string, int>>();
        var methodHits = map.Where(e => e.Methods != null).SelectMany(e => e.Methods!.Select(m => (e.From, m.Method)))
            .Distinct().ToDictionary(k => k, _ => 0);
        var mapped = new List<Site>(baseSites.Count);
        foreach (var site in renamedSites)
        {
            var (caller, hit) = MapCaller(site.Caller, map);
            if (hit is { } key) methodHits[key]++;
            if (caller != site.Caller)
            {
                if (!moved.TryGetValue((site.Caller, caller), out var categories)) moved[(site.Caller, caller)] = categories = [];
                categories[site.Category] = categories.GetValueOrDefault(site.Category) + 1;
            }
            mapped.Add(site with { Caller = caller });
        }

        var left = Count(mapped);
        var right = Count(headSites);
        var oneSided = new JsonArray();
        foreach (var key in left.Keys.Union(right.Keys).Order(SiteOrder.Instance))
        {
            int before = left.GetValueOrDefault(key), after = right.GetValueOrDefault(key);
            if (before == after) continue;
            oneSided.Add(new JsonObject { ["caller"] = key.Caller, ["member"] = key.Member, ["category"] = key.Category,
                ["opcode"] = key.Opcode, ["base"] = before, ["head"] = after });
            problems.Add($"{(before > after ? "only in base" : "only in head")} x{Math.Abs(before - after)}: "
                + $"{key.Caller} -> {key.Member} [{key.Category}, {key.Opcode}]");
        }

        var categoryTotals = new JsonObject();
        foreach (var category in baseSites.Select(s => s.Category).Union(headSites.Select(s => s.Category)).Order(StringComparer.Ordinal))
            categoryTotals[category] = new JsonObject { ["base"] = baseSites.Count(s => s.Category == category),
                ["head"] = headSites.Count(s => s.Category == category) };

        var baseMembers = CatalogAudits.CompiledMembers(baseInventory);
        var headMembers = CatalogAudits.CompiledMembers(headInventory);
        static string Member((string Kind, string Owner, string Member) m) => $"{m.Kind}:{m.Owner}.{m.Member}";
        var missingMembers = baseMembers.Except(headMembers).Select(Member).Order(StringComparer.Ordinal).ToArray();
        var addedMembers = headMembers.Except(baseMembers).Select(Member).Order(StringComparer.Ordinal).ToArray();
        problems.AddRange(missingMembers.Select(m => "compiled member only in base: " + m));
        problems.AddRange(addedMembers.Select(m => "compiled member only in head: " + m));

        var report = new JsonObject
        {
            ["passed"] = problems.Count == 0,
            ["instrumenterSha256"] = new JsonObject { ["base"] = baseInventory["instrumenterSha256"]?.DeepClone(),
                ["head"] = headInventory["instrumenterSha256"]?.DeepClone() },
            ["totals"] = new JsonObject { ["base"] = baseSites.Count, ["head"] = headSites.Count, ["categories"] = categoryTotals },
            ["compiledMembers"] = new JsonObject { ["base"] = baseMembers.Count, ["head"] = headMembers.Count,
                ["onlyInBase"] = new JsonArray(missingMembers.Select(m => (JsonNode?)m).ToArray()),
                ["onlyInHead"] = new JsonArray(addedMembers.Select(m => (JsonNode?)m).ToArray()) },
            ["movedMethods"] = new JsonArray(moved.OrderBy(p => p.Key.Old, StringComparer.Ordinal).ThenBy(p => p.Key.New, StringComparer.Ordinal)
                .Select(p => (JsonNode?)new JsonObject { ["oldCaller"] = p.Key.Old, ["newCaller"] = p.Key.New, ["sites"] = p.Value.Values.Sum(),
                    ["categories"] = new JsonObject(p.Value.OrderBy(c => c.Key, StringComparer.Ordinal)
                        .Select(c => KeyValuePair.Create(c.Key, (JsonNode?)c.Value))) }).ToArray()),
            ["mappedMethodsWithoutSites"] = new JsonArray(methodHits.Where(p => p.Value == 0)
                .Select(p => (JsonNode?)(p.Key.From + "::" + p.Key.Method)).ToArray()),
            ["oneSidedKeys"] = oneSided,
            ["notes"] = new JsonArray(OverloadNote),
            ["problems"] = new JsonArray(problems.Select(p => (JsonNode?)p).ToArray())
        };
        // A map without types keeps the report it had before type renames existed.
        if (typeRenames != null) report.Insert(report.IndexOf("movedMethods"), "typeRenames", typeRenames);
        return new(report, problems);
    }

    /// <summary>Matches a whole type name: not preceded by a name character, namespace dot or nesting slash, and not followed by
    /// a name character, dot or generic arity backtick. With nested, a type nested in the named type ("From/Inner") matches as
    /// well, so it is renamed with it; without, only the type itself counts (the existence checks).</summary>
    private static Regex TypeNamePattern(IEnumerable<string> names, bool nested) => new(
        @"(?<![\w`.$/])(?:" + string.Join("|", names.OrderByDescending(n => n.Length).Select(Regex.Escape)) + ")"
        + (nested ? @"(?![\w`.$])" : @"(?![\w`.$/])"), RegexOptions.CultureInvariant);

    /// <summary>Applies the type renames to every caller and member of the base sites. Each from must name a type in the base
    /// inventory and each to a type in the head inventory, and no two distinct base keys may become one; the report lists
    /// every rename with the number of distinct base keys it changed. Returns null when the map has no type renames.</summary>
    private static JsonArray? RenameTypes(IReadOnlyList<Site> baseSites, IReadOnlyList<Site> headSites, IReadOnlyList<TypeRename> types,
        List<string> problems, out IReadOnlyList<Site> renamed)
    {
        renamed = baseSites;
        if (types.Count == 0) return null;
        static bool Names(IReadOnlyList<Site> sites, Regex pattern) => sites.Any(s => pattern.IsMatch(s.Caller) || pattern.IsMatch(s.Member));
        foreach (var type in types)
        {
            if (!Names(baseSites, TypeNamePattern([type.From], nested: false)))
                problems.Add($"type rename from not found in the base inventory: {type.From}");
            if (!Names(headSites, TypeNamePattern([type.To], nested: false)))
                problems.Add($"type rename to not found in the head inventory: {type.To}");
        }
        var targets = types.ToDictionary(t => t.From, t => t.To, StringComparer.Ordinal);
        var all = TypeNamePattern(targets.Keys, nested: true);
        var touched = types.ToDictionary(t => t.From, _ => new HashSet<Site>(), StringComparer.Ordinal);
        string Rename(string text, Site key) => all.Replace(text, match =>
        {
            touched[match.Value].Add(key);
            return targets[match.Value];
        });
        var renamedKeys = new Dictionary<Site, Site>();
        foreach (var key in baseSites.Distinct())
            renamedKeys[key] = key with { Caller = Rename(key.Caller, key), Member = Rename(key.Member, key) };
        foreach (var group in renamedKeys.GroupBy(p => p.Value).Where(g => g.Count() > 1).OrderBy(g => g.Key, SiteOrder.Instance))
            problems.Add($"type renames collapse {group.Count()} distinct base keys into one: {group.Key.Caller} -> {group.Key.Member} "
                + $"[{group.Key.Category}, {group.Key.Opcode}]");
        renamed = baseSites.Select(site => renamedKeys[site]).ToArray();
        return new JsonArray(types.Select(t => (JsonNode?)new JsonObject { ["from"] = t.From, ["to"] = t.To,
            ["keys"] = touched[t.From].Count }).ToArray());
    }

    private static Dictionary<Site, int> Count(IEnumerable<Site> sites)
    {
        var counts = new Dictionary<Site, int>();
        foreach (var site in sites) counts[site] = counts.GetValueOrDefault(site) + 1;
        return counts;
    }

    private static readonly Regex CallerShape = new(@"^(?<return>.+?) (?<type>[^ ]+)::(?<name>[^(]+)\((?<parameters>.*)\)$", RegexOptions.CultureInvariant);

    /// <summary>Applies the first matching map entry. A method list matches the method itself and the compiler-generated
    /// types and members it owns (lambdas, display classes, local functions, state machines); lambdas of an overloaded
    /// method match by name. Without a method list the whole type and every type nested in it move.
    /// Limit: after normalisation the compiler-generated callers of same-name overloads are indistinguishable, so a site
    /// moving between two overloads of one method is not detected (reported as a note).</summary>
    internal static (string Caller, (string From, string Method)? Hit) MapCaller(string caller, IReadOnlyList<MapEntry> map)
    {
        var shape = CallerShape.Match(caller);
        if (!shape.Success) return (caller, null);
        string type = shape.Groups["type"].Value, name = shape.Groups["name"].Value, parameters = shape.Groups["parameters"].Value;
        foreach (var entry in map)
        {
            if (type != entry.From && !type.StartsWith(entry.From + "/", StringComparison.Ordinal)) continue;
            string newType = entry.To + type[entry.From.Length..];
            // Compiler-generated nested types of the moved method follow it into the new class.
            string newParameters = parameters.Replace(entry.From + "/<", entry.To + "/<", StringComparison.Ordinal);
            string Build(string method, string arguments) =>
                $"{shape.Groups["return"].Value} {newType}::{method}({arguments})";
            if (entry.Methods == null) return (Build(name, newParameters), null);
            var nested = type[entry.From.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            // A user-declared nested type is not part of any method of From; it needs its own entry.
            if (nested.Any(segment => !segment.StartsWith('<'))) continue;
            string? owner = nested.Length == 0 && !name.StartsWith('<') ? name
                : Owner(name) ?? nested.Reverse().Select(Owner).FirstOrDefault(o => o != null);
            if (owner == null) continue;
            foreach (var method in entry.Methods)
            {
                int open = method.Method.IndexOf('(');
                string methodName = open < 0 ? method.Method : method.Method[..open];
                if (methodName != owner) continue;
                bool self = name == owner;
                if (self && open >= 0 && method.Method[(open + 1)..].TrimEnd(')') != parameters) continue;
                if (method.As == null) return (Build(name, newParameters), (entry.From, method.Method));
                int aliasOpen = method.As.IndexOf('(');
                string alias = aliasOpen < 0 ? method.As : method.As[..aliasOpen];
                if (self) return (Build(alias, aliasOpen < 0 ? newParameters : method.As[(aliasOpen + 1)..].TrimEnd(')')), (entry.From, method.Method));
                string Rename(string text) => text.Replace("<" + owner + ">", "<" + alias + ">", StringComparison.Ordinal);
                newType = entry.To + Rename(type[entry.From.Length..]);
                return (Build(Rename(name), Rename(newParameters)), (entry.From, method.Method));
            }
        }
        return (caller, null);
    }

    /// <summary>The user method that owns a compiler-generated name: "&lt;M&gt;b__#_0", "&lt;M&gt;g__Local|#_0",
    /// "&lt;M&gt;d__#" and "&lt;&lt;M&gt;b__#_0&gt;d" all belong to M; "&lt;&gt;c" and display classes belong to none.</summary>
    private static string? Owner(string name)
    {
        if (!name.StartsWith('<')) return null;
        var trimmed = name.TrimStart('<');
        int close = trimmed.IndexOf('>');
        return close > 0 ? trimmed[..close] : null;
    }

    private sealed class SiteOrder : IComparer<Site>
    {
        internal static readonly SiteOrder Instance = new();
        public int Compare(Site? x, Site? y) => StringComparer.Ordinal.Compare(
            $"{x!.Caller}\t{x.Member}\t{x.Category}\t{x.Opcode}", $"{y!.Caller}\t{y.Member}\t{y.Category}\t{y.Opcode}");
    }
}
