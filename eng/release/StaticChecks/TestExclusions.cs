using System.Xml.Linq;

namespace TiaMcp.ReleaseTool;

internal static class TestExclusions
{
    internal static bool DisabledByFalse(string source, int position)
    {
        var stack = new List<(bool False, bool Else)>();
        foreach (var line in source[..Math.Min(position, source.Length)].Split('\n'))
        {
            var text = line.Split("//")[0].Trim();
            if (text.StartsWith("#if ", StringComparison.Ordinal))
                stack.Add((text[4..].Split("//")[0].Trim() is "false" or "0", false));
            else if (text == "#else" && stack.Count > 0)
                stack[^1] = (stack[^1].False, !stack[^1].Else);
            else if (text.StartsWith("#elif ", StringComparison.Ordinal) && stack.Count > 0)
                stack[^1] = (text[6..].Trim() is "false" or "0", false);
            else if (text == "#endif" && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
        }
        return stack.Any(item => item.False && !item.Else);
    }

    // The enclosing #if/#elif/#else chains at a position, one frame per open #if, directive text with whitespace normalised.
    internal static string Conditions(string source, int position)
    {
        var stack = new List<List<string>>();
        foreach (var line in source[..Math.Min(position, source.Length)].Split('\n'))
        {
            var text = System.Text.RegularExpressions.Regex.Replace(line.Split("//")[0].Trim(), @"\s+", " ");
            if (text.StartsWith("#if ", StringComparison.Ordinal)) stack.Add([text]);
            else if ((text.StartsWith("#elif ", StringComparison.Ordinal) || text == "#else") && stack.Count > 0) stack[^1].Add(text);
            else if (text == "#endif" && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
        }
        return string.Join(" / ", stack.Select(frame => string.Join(" ; ", frame)));
    }

    internal static bool TestScope(string path) => path.StartsWith("tests/", StringComparison.Ordinal) ||
        Path.GetFileName(path).Contains("Test", StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileName(path) is "Directory.Build.props" or "Directory.Build.targets" ||
        path.EndsWith(".runsettings", StringComparison.Ordinal);

    // imported: the file is a project or transitive import of a registered test project (MSBuild rule).
    internal static void Scan(CheckChange change, List<ReviewFinding> findings, bool imported = false)
    {
        if (Path.GetExtension(change.Path) is not (".csproj" or ".props" or ".targets" or ".runsettings") || change.After == null) return;
        bool testScope = TestScope(change.Path) || imported;
        IEnumerable<string> Exclusions(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return [];
            var xml = XDocument.Parse(source);
            return xml.Descendants().SelectMany(element =>
            {
                var name = element.Name.LocalName;
                if (name == "Compile")
                    return element.Attributes().Where(attribute => attribute.Name.LocalName is "Remove" or "Exclude")
                        .Where(attribute => testScope || attribute.Value.Contains("test", StringComparison.OrdinalIgnoreCase))
                        .Select(attribute => element.ToString(SaveOptions.DisableFormatting));
                if ((testScope || element.Value.Contains("test", StringComparison.OrdinalIgnoreCase)) &&
                    (name is "DefaultItemExcludes" or "DefaultExcludesInProjectFolder" ||
                     name == "EnableDefaultCompileItems" && element.Value.Trim() == "false"))
                    return [element.ToString(SaveOptions.DisableFormatting)];
                return Array.Empty<string>();
            }).Distinct(StringComparer.Ordinal);
        }
        string Filter(string? source) => string.IsNullOrWhiteSpace(source) ? "" : XDocument.Parse(source).Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "TestCaseFilter")?.Value.Trim() ?? "";
        string oldFilter = Filter(change.Before), newFilter = Filter(change.After);
        if (CheckLimitChanges.FilterNarrows(oldFilter, newFilter))
            findings.Add(new(change.Path, "test-excluded", "runsettings-filter:" + CheckLoosening.Hash(oldFilter + "->" + newFilter),
                "Runsettings test filter narrowed: " + newFilter));
        foreach (var exclusion in Exclusions(change.After).Except(Exclusions(change.Before)))
            findings.Add(new(change.Path, "test-excluded", CheckLoosening.Hash(exclusion), "Test compilation/selection exclusion added: " + exclusion));
        if (change.Before == null) return;
        string[] Includes(string source) => XDocument.Parse(source).Descendants().Where(element => element.Name.LocalName == "Compile")
            .Select(element => (string?)element.Attribute("Include")).Where(value => value != null).Cast<string>().ToArray();
        foreach (var removed in Includes(change.Before).Except(Includes(change.After)))
            if (change.Path.StartsWith("tests/", StringComparison.Ordinal) || removed.Contains("test", StringComparison.OrdinalIgnoreCase))
                findings.Add(new(change.Path, "test-excluded", "compile-include:" + CheckLoosening.Hash(removed), "Test Compile Include removed: " + removed));
    }
}
