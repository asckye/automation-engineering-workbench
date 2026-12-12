using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// The workbench runs every non-routed asynchronous operation through a controlled command (AsyncCommand) or awaits it in a
// routed handler, so a failure reaches the page's report instead of crashing the dispatcher from an unobserved async void.
public sealed class WorkbenchAsyncVoidContracts
{
    // AsyncCommand.Execute is the controlled command itself; MainWindow.OnClosing is the WPF override that cancels the first
    // close, releases resources and posts a fresh close.
    private static readonly string[] AllowedAsyncVoid = { "AsyncCommand.Execute", "MainWindow.OnClosing" };

    [Fact]
    public void Every_workbench_async_void_is_a_wired_routed_handler_or_allowed()
    {
        string app = Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src", "Workbench", "App");
        var sources = Sources(app, "*.cs").ToDictionary(path => Path.GetRelativePath(app, path), File.ReadAllText);
        var xaml = Sources(app, "*.xaml").Select(File.ReadAllText).ToArray();
        Assert.Contains(Path.Combine("Common", "Mvvm.cs"), sources.Keys);
        Assert.NotEmpty(xaml);
        Assert.Empty(AsyncVoidViolations(sources, xaml));
    }

    [Fact]
    public void Workbench_configuration_resolves_no_control_through_Find()
    {
        string configuration = Path.Combine(Repository.FindRoot(AppContext.BaseDirectory), "src", "Workbench", "App", "Configuration");
        var files = Sources(configuration, "*.cs").ToArray();
        Assert.Contains(files, path => Path.GetFileName(path) == "ConfigurationView.xaml.cs");
        Assert.Empty(files.Where(path => FindLookups(File.ReadAllText(path)) > 0).Select(path => Path.GetFileName(path)));
    }

    [Theory]
    // Non-routed signatures that master carried (ConfigurationHosts.ReviewHostAction, WorkbenchControl.UpdateControlDetail).
    [InlineData("class Hosts { async void ReviewHostAction(Button button, bool restart) { await Task.Yield(); } }", "Hosts.ReviewHostAction")]
    [InlineData("class Control { private async void UpdateControlDetail() { await Task.Yield(); } }", "Control.UpdateControlDetail")]
    // A routed signature that nothing wires is not an entry point.
    [InlineData("class Page { async void OnOrphan(object sender, RoutedEventArgs e) { await Task.Yield(); } }", "Page.OnOrphan")]
    // The allow-list names a type and a method, not a method name alone.
    [InlineData("class Other { public async void Execute(object? parameter) { await Task.Yield(); } }", "Other.Execute")]
    [InlineData("class Page { void Run() { async void Later() { await Task.Yield(); } Later(); } }", "Page.Later")]
    // A same-named handler wired by a bare name in another class does not wire this one.
    [InlineData("class Page { async void OnOpen(object sender, EventArgs e) { await Task.Yield(); } } "
        + "class Other { Other() { Opened += OnOpen; } void OnOpen(object sender, EventArgs e) { } event EventHandler Opened; }", "Page.OnOpen")]
    // Async lambdas and anonymous methods that become a void-returning delegate outside an event += are async void.
    [InlineData("using System; class Page { void Run() { Action later = async () => await Task.Yield(); later(); } }", "Page.<async-lambda>")]
    [InlineData("using System; class Page { void Run() { Action later = async delegate { await Task.Yield(); }; later(); } }", "Page.<async-delegate>")]
    public void Async_void_contract_reports_each_unrouted_or_unwired_method(string source, string expected)
    {
        var sources = new Dictionary<string, string> { ["Fixture.cs"] = source };
        Assert.Equal(new[] { expected }, AsyncVoidViolations(sources, Array.Empty<string>()).Select(v => v.Split(' ')[0]));
    }

    [Fact]
    public void Async_void_contract_accepts_wired_routed_handlers_and_the_allow_list()
    {
        var sources = new Dictionary<string, string>
        {
            ["Page.xaml.cs"] = """
                partial class Page {
                    Page() { Timer.Tick += OnTick; Child.Opened += Other.OnOpened; AddHandler(Button.ClickEvent, new RoutedEventHandler(OnRouted)); }
                    private async void OnXaml(object sender, RoutedEventArgs e) => await Task.Yield();
                    private async void OnTick(object? sender, EventArgs e) => await Task.Yield();
                    internal async void OnOpened(object? sender, System.ComponentModel.CancelEventArgs e) => await Task.Yield();
                    private async void OnRouted(object sender, RoutedEventArgs e) => await Task.Yield();
                }
                """,
            ["Mvvm.cs"] = "public class AsyncCommand { public async void Execute(object? parameter) { await Task.Yield(); } }",
            ["MainWindow.xaml.cs"] = "partial class MainWindow { protected override async void OnClosing(CancelEventArgs e) { await Task.Yield(); } }",
        };
        string[] xaml = { """<UserControl x:Class="Fixture.Page"><Button Click="OnXaml"/></UserControl>""" };
        Assert.Empty(AsyncVoidViolations(sources, xaml));
    }

    [Fact]
    public void Async_void_contract_accepts_async_lambdas_subscribed_to_handler_shaped_events_and_task_lambdas()
    {
        var sources = new Dictionary<string, string>
        {
            ["Page.cs"] = """
                using System;
                using System.Threading.Tasks;
                class Page {
                    event EventHandler Opened;
                    Page() {
                        Opened += async (sender, e) => await Task.Yield();
                        Loaded += async (_, _) => await Task.Yield();
                        Func<Task> later = async () => await Task.Yield();
                    }
                }
                """,
        };
        Assert.Empty(AsyncVoidViolations(sources, Array.Empty<string>()));
    }

    [Theory]
    [InlineData("""var stop = Find<Button>("StopServer");""", 1)]
    [InlineData("""private T Find<T>(string name) where T : FrameworkElement => (T)FindName(name);""", 1)]
    [InlineData("""var stop = StopServer; var host = (SettingsView)Window.FindName("SettingsContent");""", 0)]
    public void Find_contract_counts_generic_name_lookups(string source, int expected) => Assert.Equal(expected, FindLookups(source));

    private static IEnumerable<string> Sources(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar).Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder))
            .OrderBy(path => path, StringComparer.Ordinal);

    private static int FindLookups(string source) => Regex.Matches(source, @"\bFind<").Count;

    internal static string[] AsyncVoidViolations(IReadOnlyDictionary<string, string> sources, IReadOnlyCollection<string> xaml)
    {
        var files = sources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (File: pair.Key, Tree: CSharpSyntaxTree.ParseText(pair.Value))).ToArray();
        // Lambdas need their target delegate. Platform references resolve Action, Func and EventHandler; a delegate from an
        // assembly that is not referenced here stays unresolved and falls back to the lambda's own shape.
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("WorkbenchAsyncVoidAudit", files.Select(file => file.Tree), references);
        var violations = new List<string>();
        foreach (var (file, tree) in files)
        {
            SemanticModel? model = null;
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                string? reason;
                string qualified;
                string type = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "";
                if (node is AnonymousFunctionExpressionSyntax function)
                {
                    if (!function.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword)) continue;
                    qualified = type + ".<" + (function is AnonymousMethodExpressionSyntax ? "async-delegate" : "async-lambda") + ">";
                    reason = AnonymousReason(function, model ??= compilation.GetSemanticModel(tree));
                }
                else
                {
                    (string Name, SyntaxTokenList Modifiers, TypeSyntax ReturnType, ParameterListSyntax Parameters) member;
                    if (node is MethodDeclarationSyntax method)
                        member = (method.Identifier.ValueText, method.Modifiers, method.ReturnType, method.ParameterList);
                    else if (node is LocalFunctionStatementSyntax local)
                        member = (local.Identifier.ValueText, local.Modifiers, local.ReturnType, local.ParameterList);
                    else continue;
                    var (name, modifiers, returnType, parameters) = member;
                    if (!modifiers.Any(SyntaxKind.AsyncKeyword) || returnType.ToString() != "void") continue;
                    qualified = type + "." + name;
                    if (AllowedAsyncVoid.Contains(qualified, StringComparer.Ordinal)) continue;
                    reason = !RoutedSignature(parameters) ? "is not an (object, *EventArgs) handler"
                        : !Wired(name, type, files, xaml) ? "is not wired from its class's XAML or +=" : null;
                }
                if (reason != null)
                    violations.Add(qualified + " (" + file + ":" + (node.GetLocation().GetLineSpan().StartLinePosition.Line + 1) + ") " + reason);
            }
        }
        return violations.ToArray();
    }

    // An async lambda or anonymous method is async void when its target delegate returns void. It is accepted only as the
    // right-hand side of an event += whose handler has the (object, *EventArgs) shape.
    private static string? AnonymousReason(AnonymousFunctionExpressionSyntax function, SemanticModel model)
    {
        var target = model.GetTypeInfo(function).ConvertedType as INamedTypeSymbol;
        var invoke = target?.TypeKind == TypeKind.Delegate ? target.DelegateInvokeMethod : null;
        bool subscribed = function.Parent is AssignmentExpressionSyntax assignment
            && assignment.IsKind(SyntaxKind.AddAssignmentExpression) && assignment.Right == function;
        if (subscribed)
        {
            bool handlerShape = invoke != null
                ? invoke.ReturnsVoid && invoke.Parameters.Length == 2 && invoke.Parameters[0].Type.SpecialType == SpecialType.System_Object
                    && invoke.Parameters[1].Type.Name.EndsWith("EventArgs", StringComparison.Ordinal)
                : AnonymousParameterCount(function) == 2;
            return handlerShape ? null : "is subscribed to an event without the (object, *EventArgs) shape";
        }
        return invoke?.ReturnsVoid == true ? "is converted to a void-returning delegate outside an event +=" : null;
    }

    private static int AnonymousParameterCount(AnonymousFunctionExpressionSyntax function) => function switch
    {
        SimpleLambdaExpressionSyntax => 1,
        ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters.Count,
        AnonymousMethodExpressionSyntax method => method.ParameterList?.Parameters.Count ?? -1,
        _ => -1
    };

    private static bool RoutedSignature(ParameterListSyntax parameters) => parameters.Parameters.Count == 2
        && parameters.Parameters[0].Type?.ToString() is "object" or "object?"
        && (parameters.Parameters[1].Type?.ToString().Split('.').Last().EndsWith("EventArgs", StringComparison.Ordinal) ?? false);

    // A bare handler name counts only in the declaring class: its partial declarations and the XAML whose x:Class names it.
    // A qualified subscription (+= owner.Handler) names the declaring object explicitly and counts from any file.
    private static bool Wired(string name, string type, IEnumerable<(string File, SyntaxTree Tree)> files, IEnumerable<string> xaml)
    {
        string handler = Regex.Escape(name);
        var own = files.SelectMany(file => file.Tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            .Where(declaration => declaration.Identifier.ValueText == type).Select(declaration => declaration.ToString());
        var ownXaml = xaml.Where(text => Regex.IsMatch(text, "x:Class=\"(?:[\\w.]+\\.)?" + Regex.Escape(type) + "\""));
        string all = string.Join("\n", files.Select(file => file.Tree.ToString()));
        return ownXaml.Any(text => Regex.IsMatch(text, "=\\s*\"" + handler + "\""))
            || own.Any(code => Regex.IsMatch(code, @"\+=\s*(?:new\s+[\w.<>]+\(\s*)?" + handler + @"\b")
                || Regex.IsMatch(code, @"AddHandler\([^;]*\bnew\s+[\w.<>]+\(\s*" + handler + @"\s*\)"))
            || Regex.IsMatch(all, @"\+=\s*(?:new\s+[\w.<>]+\(\s*)?[\w.]+\." + handler + @"\b");
    }
}
