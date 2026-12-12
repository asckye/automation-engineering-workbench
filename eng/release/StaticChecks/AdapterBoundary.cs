using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

internal static class AdapterBoundary
{
    private static readonly Regex Forbidden = new(@"(?:TiaMcp\.Logic|Newtonsoft(?:\.Json)?|System\.Text\.Json|System\.Json|System\.Web\.Extensions|Utf8Json|Jil)(?:\b|/)", RegexOptions.IgnoreCase);
    private static readonly Regex LogicToken = new(@"TiaMcp\.Logic\b(?:\s*\.\s*[A-Za-z_]\w*)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Namespace = new(@"^[ \t]*namespace[ \t]+([A-Za-z_][\w.]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Property = new(@"\$\(([A-Za-z_]\w*)\)", RegexOptions.CultureInvariant);

    internal static List<string> Check(string root)
    {
        var errors = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sourceItems = new List<(string File, string Include)>();
        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        void Inspect(string path)
        {
            path = Path.GetFullPath(path);
            if (!visited.Add(path)) return;
            foreach (var node in XDocument.Load(path).Descendants())
            {
                var kind = node.Name.LocalName;
                // Source links (Compile, and the adapter's AdapterSource items that become Compile) and the plain properties they use.
                if (kind is "Compile" or "AdapterSource" && node.Attribute("Include")?.Value is { } include) sourceItems.Add((path, include));
                if (node.Parent?.Name.LocalName == "PropertyGroup" && !node.HasElements && !properties.ContainsKey(kind))
                    properties[kind] = node.Value.Replace("$(MSBuildThisFileDirectory)", Path.GetDirectoryName(path) + "/", StringComparison.Ordinal);
                if (kind is not ("Reference" or "PackageReference" or "ProjectReference")) continue;
                var value = node.Attribute("Include")?.Value ?? "";
                if (Forbidden.IsMatch(value)) errors.Add($"{Relative(path)}: forbidden {kind}: {value}");
                if (kind != "ProjectReference" || node.Attribute("ReferenceOutputAssembly")?.Value.Equals("false", StringComparison.OrdinalIgnoreCase) == true) continue;
                var target = value.Replace("$(MSBuildThisFileDirectory)", Path.GetDirectoryName(path) + "/", StringComparison.Ordinal).Replace('\\', '/');
                if (target.Contains("$(", StringComparison.Ordinal)) errors.Add($"{Relative(path)}: unevaluated project reference: {value}");
                else
                {
                    var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, target));
                    if (!File.Exists(resolved)) errors.Add($"{Relative(path)}: missing project reference: {value}"); else Inspect(resolved);
                }
            }
        }
        var folders = new[] { "src/Openness/Adapters", "src/Openness/Adapters.Contracts", "src/Core/Security" };
        IEnumerable<string> Files(string folder) => (Directory.Exists(Path.Combine(root, folder))
                ? Directory.EnumerateFiles(Path.Combine(root, folder), "*", SearchOption.AllDirectories) : [])
            .Where(path => !Relative(path).Split('/').Any(ProjectOutputs.IsOutputFolder));
        foreach (var path in folders.SelectMany(Files).Where(path => Path.GetExtension(path) is ".csproj" or ".props" or ".targets")) Inspect(path);
        var (linked, declared) = LogicNamespaces(root, sourceItems, properties);
        foreach (var path in folders.SelectMany(Files).Where(path => Path.GetExtension(path) == ".cs"))
        {
            if (Relative(path) is "src/Openness/Adapters/build/Test-AdapterInputs.cs" or "src/Openness/Adapters/build/Test-WorkerIsolation.cs") continue;
            var source = Repository.ReadSource(path);
            // JSON and host libraries: any occurrence fails, as before. TiaMcp.Logic: only a namespace declared by a src/Core/Logic source that
            // the adapter projects compile through a link (that code is part of the adapter itself); any other Logic namespace fails.
            var json = Forbidden.Matches(source).Any(match => !match.Value.StartsWith("TiaMcp.Logic", StringComparison.OrdinalIgnoreCase));
            var logic = LogicToken.Matches(source).Select(match => Regex.Replace(match.Value, @"\s+", ""))
                .FirstOrDefault(token => !Allowed(token, linked, declared));
            if (json || logic != null)
                errors.Add(Relative(path) + ": forbidden host/JSON source dependency" + (logic != null && !json ? " (" + logic + ")" : ""));
        }
        return errors;
    }

    // A token's namespace part is its longest prefix that some src/Core/Logic source declares; it is allowed only when a linked source declares it.
    private static bool Allowed(string token, HashSet<string> linked, HashSet<string> declared)
    {
        var parts = token.Split('.');
        for (var length = parts.Length; length >= 2; length--)
        {
            var candidate = string.Join(".", parts[..length]);
            if (declared.Contains(candidate)) return linked.Contains(candidate);
        }
        return false;
    }

    private static (HashSet<string> Linked, HashSet<string> Declared) LogicNamespaces(string root, List<(string File, string Include)> items,
        Dictionary<string, string> properties)
    {
        var logicRoot = Path.GetFullPath(Path.Combine(root, "src/Core/Logic")) + Path.DirectorySeparatorChar;
        static IEnumerable<string> Declares(string file) => Namespace.Matches(Repository.ReadSource(file)).Select(match => match.Groups[1].Value);
        var declared = (Directory.Exists(logicRoot) ? Directory.EnumerateFiles(logicRoot, "*.cs", SearchOption.AllDirectories) : [])
            .Where(path => !path[logicRoot.Length..].Replace('\\', '/').Split('/').Any(ProjectOutputs.IsOutputFolder))
            .SelectMany(Declares).Where(ns => ns.StartsWith("TiaMcp.Logic", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var linked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, include) in items)
            foreach (var part in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var value = part.Replace("$(MSBuildThisFileDirectory)", Path.GetDirectoryName(file) + "/", StringComparison.Ordinal);
                for (var depth = 0; depth < 4 && Property.IsMatch(value); depth++)
                    value = Property.Replace(value, match => properties.GetValueOrDefault(match.Groups[1].Value, match.Value));
                if (value.Contains("$(", StringComparison.Ordinal) || value.IndexOfAny(['*', '?', '@', '%']) >= 0) continue;
                var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, value.Replace('\\', '/')));
                if (resolved.StartsWith(logicRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(resolved))
                    linked.UnionWith(Declares(resolved).Where(declared.Contains));
            }
        return (linked, declared);
    }
}
