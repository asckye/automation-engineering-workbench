using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TiaMcp.ReleaseTool;

// A registered suite: whether its project compiles a path and, for a known filter, whether it accepts a fully qualified name.
// Accepts is null when the filter names a property other than FullyQualifiedName; such a suite is not counted.
internal sealed record TestSuite(string Name, Func<string, bool> Compiles, Func<string, bool>? Accepts);

internal sealed class SuiteRegistry
{
    private readonly HashSet<string> warned = new(StringComparer.Ordinal);

    internal TestSuite[] Suites { get; }

    internal SuiteRegistry(TestSuite[] suites) => Suites = suites;

    internal static SuiteRegistry Load(string root, Func<string, string?> read)
    {
        var text = read("tests/test-suites.json");
        if (text == null) return new([]);
        var projects = ReviewTestSources.Projects(root, read).ToDictionary(project => project.File, StringComparer.OrdinalIgnoreCase);
        var suites = new List<TestSuite>();
        foreach (var (name, value) in JsonNode.Parse(text)!.AsObject())
        {
            string project = Path.GetRelativePath(root, Path.GetFullPath(value!["project"]!.GetValue<string>(), root)).Replace('\\', '/');
            var arguments = value["arguments"]?.AsArray().Select(node => node!.GetValue<string>()).ToArray() ?? [];
            int index = Array.IndexOf(arguments, "--filter");
            Func<string, bool>? accepts = index < 0 || index + 1 >= arguments.Length ? _ => true : CheckSuiteFilters.Parse(arguments[index + 1]);
            suites.Add(new(name, projects.TryGetValue(project, out var data) ? data.Compiles : _ => false, accepts));
        }
        return new(suites.ToArray());
    }

    // Suites whose project compiles the file and whose filter accepts the name.
    internal HashSet<string> Select(string path, string name)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var suite in Suites.Where(suite => suite.Compiles(path)))
        {
            if (suite.Accepts == null)
            {
                if (warned.Add(suite.Name))
                    Console.WriteLine($"check-loosening: warning: suite {suite.Name} filters on a property other than FullyQualifiedName; not counted");
                continue;
            }
            if (suite.Accepts(name)) selected.Add(suite.Name);
        }
        return selected;
    }
}

internal static class CheckSuiteFilters
{
    // xUnit test names: namespace '.' type, '+' between nested types, '.' method.
    internal static string FullyQualifiedName(MethodDeclarationSyntax method)
    {
        string space = string.Join(".", method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(ns => ns.Name.ToString()));
        string types = string.Join("+", method.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(type => type.Identifier.ValueText));
        return (space.Length == 0 ? "" : space + ".") + types + "." + method.Identifier.ValueText;
    }

    // VSTest filter syntax over FullyQualifiedName: ~ (contains), !~, =, !=, &, |, parentheses; a bare value means contains.
    // Returns null when another property is used.
    internal static Func<string, bool>? Parse(string filter)
    {
        int position = 0;
        bool unknown = false;
        Func<string, bool> Or()
        {
            var left = And();
            while (position < filter.Length && filter[position] == '|')
            {
                position++;
                var first = left; var second = And();
                left = name => first(name) || second(name);
            }
            return left;
        }
        Func<string, bool> And()
        {
            var left = Factor();
            while (position < filter.Length && filter[position] == '&')
            {
                position++;
                var first = left; var second = Factor();
                left = name => first(name) && second(name);
            }
            return left;
        }
        Func<string, bool> Factor()
        {
            while (position < filter.Length && char.IsWhiteSpace(filter[position])) position++;
            if (position < filter.Length && filter[position] == '(')
            {
                position++;
                var inner = Or();
                if (position < filter.Length && filter[position] == ')') position++;
                return inner;
            }
            int start = position;
            while (position < filter.Length && filter[position] is not ('&' or '|' or ')')) position++;
            string condition = filter[start..position].Trim();
            string[] operators = ["!~", "!=", "~", "="];
            var op = operators.Select(text => (Text: text, Index: condition.IndexOf(text, StringComparison.Ordinal)))
                .Where(item => item.Index > 0).OrderBy(item => item.Index).ThenByDescending(item => item.Text.Length).FirstOrDefault();
            string property = op.Text == null ? "FullyQualifiedName" : condition[..op.Index].Trim();
            string value = op.Text == null ? condition : condition[(op.Index + op.Text.Length)..].Trim();
            if (!property.Equals("FullyQualifiedName", StringComparison.OrdinalIgnoreCase)) unknown = true;
            return (op.Text ?? "~") switch
            {
                "~" => name => name.Contains(value, StringComparison.OrdinalIgnoreCase),
                "!~" => name => !name.Contains(value, StringComparison.OrdinalIgnoreCase),
                "=" => name => name.Equals(value, StringComparison.OrdinalIgnoreCase),
                _ => name => !name.Equals(value, StringComparison.OrdinalIgnoreCase)
            };
        }
        var result = Or();
        return unknown ? null : result;
    }
}
