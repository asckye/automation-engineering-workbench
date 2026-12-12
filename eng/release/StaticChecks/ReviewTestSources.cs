using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Text.Json.Nodes;
using TiaMcp.BuildCommon;

namespace TiaMcp.ReleaseTool;

// A registered test project: its repository-relative project file and whether it compiles a repository-relative path.
internal sealed record ReviewTestProject(string File, Func<string, bool> Compiles);

internal static class ReviewTestSources
{
    internal static Func<string, bool> Create(string root) => Create(root, null);

    // read maps a repository-relative path to its text (null when missing); the default reads the working tree.
    // conditions: a Compile include carrying a Condition (on itself or its ItemGroup) does not count as compiling the file.
    internal static Func<string, bool> Create(string root, Func<string, string?>? read, bool conditions = false)
    {
        var projects = Projects(root, read, conditions);
        // Check scripts, Python or file-based C# programs that no project compiles, are test sources too.
        return path => (path.EndsWith(".py", StringComparison.Ordinal) || path.EndsWith(".cs", StringComparison.Ordinal)) && CheckLoosening.CheckScript(path) ||
            path.EndsWith(".cs", StringComparison.Ordinal) && !path.Split('/').Any(ProjectOutputs.IsOutputFolder) &&
            projects.Any(project => project.Compiles(path));
    }

    internal static Func<string, string?> WorkingTree(string root) => relative =>
        File.Exists(Path.Combine(root, relative)) ? File.ReadAllText(Path.Combine(root, relative)) : null;

    // files, when given, receives every project and transitively imported file of the registered test projects.
    internal static ReviewTestProject[] Projects(string root, Func<string, string?>? read = null, bool conditions = false,
        HashSet<string>? files = null)
    {
        read ??= WorkingTree(root);
        string Relative(string full) => Path.GetRelativePath(root, full).Replace('\\', '/');
        var projects = new List<ReviewTestProject>();
        var catalogText = read("tests/test-suites.json");
        var catalog = catalogText != null ? JsonNode.Parse(catalogText)!.AsObject() : new JsonObject();
        foreach (string project in catalog.Select(pair => Path.GetFullPath(pair.Value!["project"]!.GetValue<string>(), root)).Distinct())
        {
            if (Path.GetRelativePath(root, project).Split(Path.DirectorySeparatorChar).Any(ProjectOutputs.IsOutputFolder)) continue;
            string folder = Path.GetDirectoryName(project)!;
            var documents = new List<(XDocument Xml, string Directory)>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Read(string file)
            {
                if (!visited.Add(file) || read(Relative(file)) is not { } text) return;
                var xml = XDocument.Parse(text);
                string importedDirectory = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
                documents.Add((xml, importedDirectory));
                files?.Add(Relative(file));
                foreach (var import in xml.Descendants("Import").Attributes("Project"))
                {
                    string value = import.Value.Replace("$(MSBuildThisFileDirectory)", importedDirectory, StringComparison.Ordinal);
                    if (value.Contains("$(", StringComparison.Ordinal)) continue;
                    Read(Path.GetFullPath(value, importedDirectory));
                }
            }
            Read(project);
            if (documents.Count == 0) throw new FileNotFoundException("Registered test project not found", project);
            string[] Patterns(string attribute) => documents.SelectMany(document => document.Xml.Descendants("Compile")
                .Where(element => !conditions || attribute != "Include" ||
                    element.Attribute("Condition") == null && element.Parent?.Attribute("Condition") == null)
                .Attributes(attribute).SelectMany(value => value.Value.Split(';')).Select(value => value
                    .Replace("$(MSBuildThisFileDirectory)", document.Directory, StringComparison.Ordinal)
                    .Replace("$(MSBuildProjectDirectory)", folder, StringComparison.Ordinal)))
                .Where(value => !value.Contains("$(", StringComparison.Ordinal))
                .Select(value => Relative(Path.GetFullPath(value, folder))).ToArray();
            string directory = Relative(folder) + "/";
            bool defaults = !documents.SelectMany(document => document.Xml.Descendants("EnableDefaultCompileItems")).Any(value => value.Value == "false");
            string[] includes = Patterns("Include"), removes = Patterns("Remove").Concat(Patterns("Exclude")).ToArray();
            projects.Add(new(Relative(project), path => path.EndsWith(".cs", StringComparison.Ordinal) &&
                !path.Split('/').Any(ProjectOutputs.IsOutputFolder) &&
                (defaults && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase) || includes.Any(pattern => Matches(path, pattern))) &&
                !removes.Any(pattern => Matches(path, pattern))));
        }
        return projects.ToArray();
    }

    private static bool Matches(string path, string pattern) => Regex.IsMatch(path,
        "^" + Regex.Escape(pattern).Replace("\\*\\*/", "(?:.*/)?").Replace("\\*\\*", ".*").Replace("\\*", "[^/]*").Replace("\\?", ".") + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
