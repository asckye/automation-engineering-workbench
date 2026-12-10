using System.Text.Json.Nodes;

namespace TiaMcp.ReleaseTool;

// Source path -> package path. A checkout keeps static package assets under content/; a package carries them at its root.
// Unmapped paths are their own package path. An extracted package has no map and is read as package paths throughout.
internal sealed class PackageMap
{
    internal const string MapPath = "eng/release/package-map.json";
    internal static readonly PackageMap Identity = new([]);
    internal IReadOnlyList<(string Source, string Package)> Rows { get; }

    private PackageMap(IReadOnlyList<(string Source, string Package)> rows) => Rows = rows;

    // The map file itself marks a checkout: no package carries it (a test pins that), while older packages shipped the .slnx.
    internal static bool IsDevelopmentRoot(string root) => File.Exists(Path.Combine(root, MapPath));

    internal static PackageMap Load(string root) =>
        IsDevelopmentRoot(root) ? Parse(File.ReadAllText(Path.Combine(root, MapPath))) : Identity;

    internal static PackageMap Parse(string json)
    {
        var data = JsonNode.Parse(json) as JsonObject ?? throw new ReleaseException("Package map must be a JSON object");
        if (data["schemaVersion"]?.ToJsonString() != "1") throw new ReleaseException("Unsupported package map schema");
        if (data["rows"] is not JsonArray array || array.Count == 0) throw new ReleaseException("Package map needs a non-empty rows list");
        var rows = new List<(string Source, string Package)>();
        foreach (var node in array)
        {
            if (node is not JsonObject row || row.Count != 2) throw new ReleaseException("Package map row needs exactly source and package");
            string source = row["source"]?.GetValue<string>() ?? throw new ReleaseException("Package map row has no source");
            string package = row["package"]?.GetValue<string>() ?? throw new ReleaseException("Package map row has no package");
            foreach (var path in new[] { source, package })
                if (!path.EndsWith('/') || !DeliveryRules.PlainPath(path.TrimEnd('/')))
                    throw new ReleaseException("Package map paths must be plain folder prefixes ending in '/': " + path);
            if (source == package) throw new ReleaseException("Package map row maps a folder to itself: " + source);
            rows.Add((source, package));
        }
        for (int i = 0; i < rows.Count; i++)
            for (int j = 0; j < rows.Count; j++)
            {
                if (i == j) continue;
                if (rows[j].Source.StartsWith(rows[i].Source, StringComparison.Ordinal))
                    throw new ReleaseException($"Package map sources overlap: {rows[i].Source} and {rows[j].Source}");
                if (rows[j].Package.StartsWith(rows[i].Package, StringComparison.Ordinal))
                    throw new ReleaseException($"Package map package prefixes overlap: {rows[i].Package} and {rows[j].Package}");
            }
        foreach (var (source, _) in rows)
            if (rows.Any(row => source.StartsWith(row.Package, StringComparison.Ordinal) || row.Package.StartsWith(source, StringComparison.Ordinal)))
                throw new ReleaseException("Package map source lies inside a package prefix: " + source);
        return new PackageMap(rows);
    }

    // A folder name without its trailing slash (a resource such as "templates") maps like the folder.
    internal string ToPackage(string source) => Translate(source, row => row.Source, row => row.Package);

    internal string ToSource(string package) => Translate(package, row => row.Package, row => row.Source);

    private string Translate(string path, Func<(string Source, string Package), string> from, Func<(string Source, string Package), string> to)
    {
        foreach (var row in Rows)
        {
            string prefix = from(row);
            if (path == prefix.TrimEnd('/')) return to(row).TrimEnd('/');
            if (path.StartsWith(prefix, StringComparison.Ordinal)) return to(row) + path[prefix.Length..];
        }
        return path;
    }

    // A mapped row must move something, and no tracked file may sit at a mapped package path itself:
    // it would collide with (or shadow) the mapped copy in the package.
    internal IReadOnlyList<string> Errors(IEnumerable<string> tracked)
    {
        var files = tracked.ToArray();
        var errors = new List<string>();
        foreach (var (source, package) in Rows)
        {
            if (!files.Any(file => file.StartsWith(source, StringComparison.Ordinal)))
                errors.Add("Package map source has no tracked file: " + source);
            errors.AddRange(files.Where(file => file.StartsWith(package, StringComparison.Ordinal))
                .Select(file => $"Tracked file {file} sits at a mapped package path; keep it under {source}"));
        }
        return errors;
    }

    internal void Require(IEnumerable<string> tracked)
    {
        var errors = Errors(tracked);
        if (errors.Count != 0) throw new ReleaseException(string.Join(Environment.NewLine, errors));
    }
}
