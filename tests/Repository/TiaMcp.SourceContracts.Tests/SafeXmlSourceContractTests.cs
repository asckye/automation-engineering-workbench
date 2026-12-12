using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;
using Xunit;
using Xunit.Abstractions;

namespace TiaMcp.SourceContracts.Tests;

public sealed class SafeXmlSourceContractTests(ITestOutputHelper output)
{
    [Fact]
    public void Linq_to_xml_uses_safe_parsers_and_readers()
    {
        string src = Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src");
        var findings = new List<string>();
        int scanned = 0;
        foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            string path = Path.GetRelativePath(src, file).Replace('\\', '/');
            if (path == "Openness/Adapters.Contracts/Common/SafeXml.cs" || path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)) continue;
            scanned++;
            findings.AddRange(Findings(path, File.ReadAllText(file)));
        }
        foreach (string finding in findings) output.WriteLine(finding);
        Assert.True(scanned > 0, "Expected at least one production C# file to scan.");
        Assert.Empty(findings);
    }

    [Fact]
    public void Loads_follow_the_nearest_reader_and_settings_declarations()
    {
        const string source = """
            class Example {
                void Good(Stream input) {
                    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 512 };
                    using (var reader = XmlReader.Create(input, settings)) XDocument.Load(reader);
                    XElement.Load(TiaMcp.Adapters.Contracts.SafeXml.Open(input));
                }
                void Bad(Stream input, string path) {
                    XDocument.Load(path);
                    using var reader = input;
                    XDocument.Load(reader);
                    var settings = GetSettings();
                    using var xml = XmlReader.Create(input, settings);
                    XElement.Load(xml);
                    XmlReader.Create(input);
            #if OTHER_RELEASE
                    XDocument.Parse(path);
            #endif
                    XmlReader.Create(input, null);
                    var uncheckedSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersInDocument = 512 };
                    XmlReader.Create(input, new() { DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersInDocument = 512 });
                    XmlReaderSettings incomplete = new() { DtdProcessing = DtdProcessing.Ignore, MaxCharactersInDocument = 512 };
                    XmlReader.Create(input, GetSettings());
                    var unlimited = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 0 };
                }
                void GoodTargetTyped(Stream input) {
                    XmlReaderSettings bounded = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512 };
                    using var first = XmlReader.Create(input, bounded);
                    XElement.Load(first);
                    using var second = XmlReader.Create(input, new() {
                        DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 512 });
                    XDocument.Load(second);
                }
            }
            """;
        Assert.Equal(new[] {
            "Example.cs:8 XDocument.Load", "Example.cs:10 XDocument.Load", "Example.cs:12 XmlReader.Create requires settings", "Example.cs:13 XElement.Load",
            "Example.cs:14 XmlReader.Create requires settings", "Example.cs:16 XDocument.Parse", "Example.cs:18 XmlReader.Create requires settings",
            "Example.cs:19 XmlReaderSettings requires safe DtdProcessing, null XmlResolver and nonzero MaxCharactersInDocument",
            "Example.cs:20 XmlReaderSettings requires safe DtdProcessing, null XmlResolver and nonzero MaxCharactersInDocument",
            "Example.cs:21 XmlReaderSettings requires safe DtdProcessing, null XmlResolver and nonzero MaxCharactersInDocument",
            "Example.cs:22 XmlReader.Create requires settings",
            "Example.cs:23 XmlReaderSettings requires safe DtdProcessing, null XmlResolver and nonzero MaxCharactersInDocument"
        }, Findings("Example.cs", source));
    }

    private static IEnumerable<string> Findings(string path, string source)
    {
        if (!source.Contains("XmlReader") && !source.Contains("XDocument") && !source.Contains("XElement")) yield break;
        // Include calls in every release branch and keep their source line numbers.
        string allBranches = Regex.Replace(source, @"(?m)^[ \t]*#(?:if|elif|else|endif)\b[^\r\n]*", "");
        var root = CSharpSyntaxTree.ParseText(allBranches).GetRoot();
        var variables = root.DescendantNodes().OfType<VariableDeclaratorSyntax>().ToArray();
        foreach (var node in root.DescendantNodes())
        {
            string? problem = null;
            if (node is BaseObjectCreationExpressionSyntax creation && IsSettings(creation) && !HasSafeProperties(creation))
                problem = "XmlReaderSettings requires safe DtdProcessing, null XmlResolver and nonzero MaxCharactersInDocument";
            if (node is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax member)
            {
                string type = member.Expression.GetLastToken().ValueText;
                string method = member.Name.Identifier.ValueText;
                var args = call.ArgumentList.Arguments;
                if (type == "XmlReader" && method == "Create" && !HasSettings(call))
                    problem = "XmlReader.Create requires settings";
                if (type is "XDocument" or "XElement" && (method == "Parse" || method == "Load" && !SafeLoad(args.FirstOrDefault()?.Expression)))
                    problem = type + "." + method;
            }
            if (problem != null) yield return $"{path}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {problem}";
        }

        ExpressionSyntax? Initializer(ExpressionSyntax? expression) => expression is IdentifierNameSyntax name
            ? variables.LastOrDefault(v => v.SpanStart < name.SpanStart && v.Identifier.ValueText == name.Identifier.ValueText)?.Initializer?.Value
            : null;

        bool SafeLoad(ExpressionSyntax? argument)
        {
            if (IsCall(argument, "SafeXml", "Open")) return true;
            var reader = Initializer(argument);
            if (IsCall(reader, "SafeXml", "Open")) return true;
            return reader is InvocationExpressionSyntax create && IsCall(create, "XmlReader", "Create") && HasSettings(create);
        }

        bool HasSettings(InvocationExpressionSyntax create)
        {
            var settings = SettingsArgument(create);
            // Properties are checked once at the creation site, including when several readers share settings.
            return (Initializer(settings) ?? settings) is BaseObjectCreationExpressionSyntax creation && IsSettings(creation);
        }
    }

    private static ExpressionSyntax? SettingsArgument(InvocationExpressionSyntax call)
    {
        var args = call.ArgumentList.Arguments;
        return args.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "settings")?.Expression ??
            (args.ElementAtOrDefault(1) is { NameColon: null } positional ? positional.Expression : null);
    }

    private static bool IsCall(ExpressionSyntax? expression, string type, string method) =>
        expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } &&
        member.Expression.GetLastToken().ValueText == type && member.Name.Identifier.ValueText == method;

    private static bool IsSettings(BaseObjectCreationExpressionSyntax creation)
    {
        if (creation is ObjectCreationExpressionSyntax typed) return typed.Type.GetLastToken().ValueText == "XmlReaderSettings";
        return creation.Parent switch
        {
            EqualsValueClauseSyntax { Parent.Parent: VariableDeclarationSyntax declaration } =>
                declaration.Type.GetLastToken().ValueText == "XmlReaderSettings",
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type.GetLastToken().ValueText == "XmlReaderSettings",
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => IsCall(call, "XmlReader", "Create") && SettingsArgument(call) == creation,
            _ => false
        };
    }

    private static bool HasSafeProperties(BaseObjectCreationExpressionSyntax creation)
    {
        var properties = creation.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>().ToArray();
        return properties != null && properties.Any(p => p.Left.ToString() == "DtdProcessing" &&
                p.Right is MemberAccessExpressionSyntax dtd && dtd.Expression.GetLastToken().ValueText == "DtdProcessing" &&
                dtd.Name.Identifier.ValueText is "Prohibit" or "Ignore")
            && properties.Any(p => p.Left.ToString() == "XmlResolver" && p.Right.IsKind(SyntaxKind.NullLiteralExpression))
            && properties.Any(p => p.Left.ToString() == "MaxCharactersInDocument" &&
                p.Right is not LiteralExpressionSyntax { Token.Value: 0 or 0U or 0L or 0UL });
    }
}
