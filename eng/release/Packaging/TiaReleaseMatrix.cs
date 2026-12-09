using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.ReleaseTool;

// Reads the release matrix (eng/msbuild/TiaReleases.props) and the release traversal (eng/msbuild/TiaReleases.proj) as XML,
// so selection, prepare and the static checks use exactly the rows MSBuild builds.
internal static partial class TiaReleaseMatrix
{
    internal const string MatrixPath = "eng/msbuild/TiaReleases.props";
    internal const string TraversalPath = "eng/msbuild/TiaReleases.proj";
    private const string RootPrefix = "$(_TiaReleaseRoot)";
    private const string ApiPrefix = "$(SiemensEngineeringDirectory)/";

    internal sealed record Release(string Key, string PublicApi);
    internal sealed record Module(string ApiName, string FileName, string ExpectedIdentity);
    internal sealed record Row(string Kind, string Path, string Key);

    [GeneratedRegex(@"^'\$\(AdapterReleaseKey\)' == '(?<key>[^']+)'$")]
    private static partial Regex KeyCondition();

    private static XDocument Load(string root, string path)
    {
        var full = System.IO.Path.Combine(root, path);
        if (!File.Exists(full)) throw new ReleaseException("Release matrix file is missing: " + path);
        return XDocument.Load(full);
    }

    internal static IReadOnlyList<Release> Releases(string root)
    {
        var matrix = Load(root, MatrixPath);
        var keys = matrix.Descendants("TiaReleaseKeys").Select(element => element.Value).SingleOrDefault()
            ?? throw new ReleaseException(MatrixPath + " must declare TiaReleaseKeys once");
        var rows = matrix.Descendants("TiaRelease").Select(row => new Release((string?)row.Attribute("Include") ?? "",
            (string?)row.Attribute("PublicApi") ?? throw new ReleaseException(MatrixPath + " row without PublicApi"))).ToArray();
        if (!rows.Select(row => row.Key).SequenceEqual(keys.Split(';')))
            throw new ReleaseException(MatrixPath + " rows differ from TiaReleaseKeys: " + keys);
        return rows;
    }

    internal static Release Get(string root, string key) => Releases(root).SingleOrDefault(row => row.Key == key)
        ?? throw new ReleaseException("Release matrix has no row " + key);

    internal static IReadOnlyList<Module> Modules(string root, string key)
    {
        Get(root, key);
        var modules = Load(root, MatrixPath).Descendants("ItemGroup")
            .Where(group => KeyCondition().Match((string?)group.Attribute("Condition") ?? "") is { Success: true } match && match.Groups["key"].Value == key)
            .SelectMany(group => group.Elements("AdapterApi")).Select(item =>
            {
                var include = (string?)item.Attribute("Include") ?? "";
                if (!include.StartsWith(ApiPrefix, StringComparison.Ordinal) || include[ApiPrefix.Length..].Contains('/'))
                    throw new ReleaseException(MatrixPath + " module outside the SDK directory: " + include);
                return new Module((string?)item.Element("ApiName") ?? "", include[ApiPrefix.Length..], (string?)item.Element("ExpectedIdentity") ?? "");
            }).ToArray();
        if (modules.Length == 0) throw new ReleaseException(MatrixPath + " lists no Siemens modules for " + key);
        return modules;
    }

    // Repository-relative project paths ('/'), in traversal order: per release the adapter, then its worker.
    internal static IReadOnlyList<Row> Projects(string root)
    {
        var keys = Releases(root).Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        return Load(root, TraversalPath).Descendants("TiaReleaseProject").Select(row =>
        {
            var include = (string?)row.Attribute("Include") ?? "";
            var key = (string?)row.Attribute("TiaReleaseKey") ?? "";
            if (!include.StartsWith(RootPrefix, StringComparison.Ordinal) || !keys.Contains(key))
                throw new ReleaseException(TraversalPath + " row is outside the repository or the matrix: " + include + " " + key);
            return new Row((string?)row.Attribute("Kind") ?? "", include[RootPrefix.Length..], key);
        }).ToArray();
    }
}
