using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

public sealed class TestDeadlineContracts
{
    private static readonly string[] Files =
    [
        "tests/Adapters/TiaMcp.Adapters.Contracts.Tests/StepFailureStatusTests.cs",
        "tests/Repository/TiaMcp.SourceContracts.Tests/NotFoundSources.cs",
        "tests/FoundationHost/TiaMcp.ToolPipeline.Tests/ConcurrencyTests.cs",
        "tests/FoundationHost/TiaMcp.ToolPipeline.Tests/PipelineTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/ConcurrencyTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Transport/EngineHttpSessionTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Transport/EngineHttpTakeoverTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/EngineWorkerClientTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/PlcExchange/ExportPublicationTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Regression/FixR1RegressionTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/FoundationProcessLeaseTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Infrastructure/FixtureSessionClock.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Session/NoLockTakeoverTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Analysis/OfflineSymbolManifestTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Transport/OperatorProtocolTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Transport/OperatorSessionTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/PlcWorkerTimeoutTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Admission/PortedPortalAdmissionTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Program.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Online/RuntimeChannelDiagnosticsTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Session/SessionStateTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Outcomes/UnknownSettlementTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Outcomes/UnknownSettlementBudgetTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/SharedWorkerRegressionTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Transport/WorkbenchControlHostTests.cs",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/WorkerClientTests.cs",
        "tests/Adapters/TiaMcp.Adapters.Contracts.Tests/StudioThreadGuardTests.cs",
        "tests/KeptCode/TiaMcp.KeptCode.Tests/ApprovalTests.cs",
        "tests/KeptCode/TiaMcp.KeptCode.Tests/ImportStagingTests.cs",
        "tests/KeptCode/TiaMcp.KeptCode.Tests/V4ProtocolRulesTests.cs",
        "tests/Release/TiaMcp.ReleaseTool.Tests/PlainReleaseTests.cs",
        "tests/Release/TiaMcp.ReleaseTool.Tests/ReleaseSingleStageTests.cs",
        "tests/Release/TiaMcp.ReleaseTool.Tests/ReleaseValidationTests.cs",
        "tests/Repository/TiaMcp.SourceContracts.Tests/ScriptClientTests.cs",
        "tests/Shared/TiaMcp.WorkbenchControl.Tests/PipeSecurityTests.cs",
        "tests/Studio/TiaOpenness.Core.Tests/BridgeChannelTests.cs",
        "tests/Studio/TiaOpenness.Core.Tests/CallJournalTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/ApprovalServiceTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/HostLifecycleTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/McpPanelTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/ResponsivenessTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/UnifiedDesktopTests.Menu.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/VciPanelTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/WorkbenchApprovalConfirmationTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/WorkbenchControlPipeTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/WorkbenchControlTests.cs",
        "tests/Studio/TiaOpenness.Gui.Tests/WorkbenchMcpPrefillTests.cs",
        "tests/Tools/TiaMcp.ShippedTools.Tests/PluginLauncherTests.cs",
        "tests/Updater/TiaMcp.Updater.Tests/UpdaterTests.cs",
        "tests/WorkerChannel/TiaMcp.WorkerChannel.Tests/ProtocolTests.cs",
    ];

    // Exact statements retain the approved sampling window, expired budgets and fixture behaviour.
    private static readonly HashSet<string> Remains = new(StringComparer.Ordinal)
    {
        // D3, maintainer-approved 2026-11-26
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Transport/EngineHttpSessionTests.cs|" +
            "Assert.True(process.WaitForExit(10_000), \"Owned fixture host did not exit.\");",
        "tests/FoundationHost/TiaMcp.ToolPipeline.Tests/PipelineTests.cs|while (duration.Elapsed < TimeSpan.FromSeconds(5))",
        "tests/WorkerChannel/TiaMcp.WorkerChannel.Tests/ProtocolTests.cs|await " +
            "Assert.ThrowsAsync<ChannelFaultException>(()=>wire.Client.ConnectAsync(TimeSpan.FromMilliseconds(40)));",
        "tests/Studio/TiaOpenness.Gui.Tests/WorkbenchControlTests.cs|entered.Set(); release.Wait(TimeSpan.FromSeconds(2));",
        "tests/Studio/TiaOpenness.Gui.Tests/WorkbenchControlTests.cs|entered.Set(); release.Wait(TimeSpan.FromSeconds(4));",
        "tests/Tools/TiaMcp.ShippedTools.Tests/PluginLauncherTests.cs|process.Kill(); process.WaitForExit(15000);",
        // Review M4 approves these two native-delay measurement bounds.
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/PlcWorkerTimeoutTests.cs|" +
            "Assert.True(elapsed.Elapsed < TimeSpan.FromMilliseconds(1300), \"The " +
            "default budget must detach before the former 1300 ms native reply.\");",
        "tests/FoundationHost/TiaMcp.FoundationHost.Tests/Worker/PlcWorkerTimeoutTests.cs|" +
            "Assert.True(elapsed.Elapsed < TimeSpan.FromMilliseconds(1300), \"The " +
            "compile or environment budget must detach before 1300 ms.\");",
    };

    [Fact]
    public void ApprovedWaitsUseHangGuardsAndRetainOnlyTheListedShortLimits()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory);
        var failures = new List<string>();
        foreach (string path in Files)
        {
            var source = File.ReadAllText(Path.Combine(root, path));
            foreach (var lineNumber in SplitShortLimits(source)) failures.Add($"{path}({lineNumber}): short local deadline");
            int number = 0;
            using var reader = new StringReader(source);
            while (reader.ReadLine() is string line)
            {
                number++;
                bool wait = Regex.IsMatch(line,
                    @"\b(?:WaitAsync|WaitForExit|Wait|Join|SpinUntil|SignalAndWait|ConnectAsync|TryEnter|CancellationTokenSource)\(");
                bool elapsed = line.Contains(".Elapsed", StringComparison.Ordinal) && line.Contains('<');
                if (!wait && !elapsed) continue;
                var limits = Regex.Matches(line,
                    @"TimeSpan\.From(?<unit>Seconds|Milliseconds)\((?<value>[\d.]+)\)|(?:WaitForExit|Wait|Join|ConnectAsync)\((?<milliseconds>[\d_]+)");
                bool shortLimit = limits.Cast<Match>().Any(match => match.Groups["milliseconds"].Success
                    ? double.Parse(match.Groups["milliseconds"].Value.Replace("_", ""), CultureInfo.InvariantCulture) < 30_000
                    : double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture)
                        < (match.Groups["unit"].Value == "Seconds" ? 30 : 30_000));
                if (shortLimit && !Remains.Contains(path + "|" + line.Trim())) failures.Add(path + "(" + number + "): " + line.Trim());
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData("var budget = TimeSpan.FromSeconds(10);", "Assert.True(timer.Elapsed < budget);", true)]
    [InlineData("TimeSpan budget; budget = TimeSpan.FromMilliseconds(125);", "await task.WaitAsync(budget);", true)]
    [InlineData("var budget = TimeSpan.FromSeconds(30);", "await task.WaitAsync(budget);", false)]
    [InlineData("var budget = TimeSpan.FromSeconds(2);", "Report(budget);", false)]
    public void DetectsShortLocalDeadlinesInTheMethodThatUsesThem(string assignment, string use, bool flagged)
    {
        var source = "class C { void Test() {\n" + assignment + "\n" + use + "\n}\n"
            + "void Other(TimeSpan budget) { task.Wait(budget); } }";
        Assert.Equal(flagged ? new[] { 3 } : Array.Empty<int>(), SplitShortLimits(source));
    }

    private static IEnumerable<int> SplitShortLimits(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var root = tree.GetRoot();
        var locals = new Dictionary<ISymbol, int>(SymbolEqualityComparer.Default);
        var model = CSharpCompilation.Create("Deadlines", [tree]).GetSemanticModel(tree);
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax factory || factory.Expression.GetLastToken().ValueText != "TimeSpan"
                || factory.Name.Identifier.ValueText is not ("FromSeconds" or "FromMilliseconds")
                || call.ArgumentList.Arguments is not [var argument] || argument.Expression is not LiteralExpressionSyntax literal
                || !literal.IsKind(SyntaxKind.NumericLiteralExpression) || literal.Token.Value is not IConvertible value
                || value.ToDouble(CultureInfo.InvariantCulture)
                    >= (factory.Name.Identifier.ValueText == "FromSeconds" ? 30 : 30_000)) continue;
            var local = call.Parent switch
            {
                EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } => model.GetDeclaredSymbol(variable),
                AssignmentExpressionSyntax assignment when assignment.Right == call => model.GetSymbolInfo(assignment.Left).Symbol,
                _ => null
            };
            if (local is ILocalSymbol) locals.TryAdd(local, call.Span.End);
        }
        if (locals.Count == 0) yield break;
        foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (model.GetSymbolInfo(name).Symbol is not ILocalSymbol local || !locals.TryGetValue(local, out int assigned)
                || assigned > name.SpanStart) continue;
            bool elapsed = name.Ancestors().OfType<BinaryExpressionSyntax>().Any(comparison => comparison.IsKind(SyntaxKind.LessThanExpression)
                && comparison.Right.Span.Contains(name.Span) && comparison.Left.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
                    .Any(member => member.Name.Identifier.ValueText.StartsWith("Elapsed", StringComparison.Ordinal)));
            bool wait = name.Ancestors().OfType<ArgumentSyntax>().Any(arg => arg.Parent?.Parent switch
            {
                InvocationExpressionSyntax invocation => invocation.Expression.GetLastToken().ValueText
                    is "WaitAsync" or "WaitForExit" or "Wait" or "Join" or "SpinUntil" or "SignalAndWait" or "ConnectAsync" or "TryEnter",
                ObjectCreationExpressionSyntax creation => creation.Type.ToString().EndsWith("CancellationTokenSource", StringComparison.Ordinal),
                _ => false
            });
            if (elapsed || wait) yield return name.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        }
    }
}
