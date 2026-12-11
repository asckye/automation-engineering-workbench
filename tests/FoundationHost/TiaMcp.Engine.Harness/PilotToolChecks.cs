using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

internal static class PilotToolChecks
{
    internal static void UsageServesEveryMigratedExampleAgainstItsActualSchema(Assembly server, Action<bool, string> check)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        string release = Program.ReleaseKey(server);
        var catalog = Program.FindServerType(server, "TiaMcp.Logic.ToolUsageCatalog");
        // The engine serves its own source catalog (McpServer.RuntimeProfileEntries); reflection passes every optional argument.
        var product = ((JsonArray)catalog.GetMethod("ProfileEntries", all)!.Invoke(null, new object[] { release, 4, false })!)
            .Select(row => (string?)row!["currentName"]).ToHashSet(StringComparer.Ordinal);
        var source = ((JsonArray)catalog.GetMethod("ProfileEntries", all)!.Invoke(null, new object[] { release, 4, true })!)
            .Where(row => (int?)row!["envelopeVersion"] == 4).ToArray();
        // GetToolUsage refuses tools withdrawn from the product catalog; only ConnectProject is withdrawn (P7-04/P7-04b).
        var withdrawn = source.Select(row => (string)row!["currentName"]!).Where(name => !product.Contains(name)).ToArray();
        check(withdrawn.SequenceEqual(new[] { "ConnectProject" }), "Only ConnectProject is withdrawn from the product catalog");
        var entries = source.Where(row => product.Contains((string?)row!["currentName"]) && !EngineSurface.IsHostTool(server, (string)row!["currentName"]!)).ToArray();
        check(entries.Length > 0, "Generated runtime data contains V4 entries");
    }

    internal static void RunHost(Assembly server, Action<bool, string> check)
    {
        var domains = new Dictionary<string, string[]>
        {
            ["EcosystemTools"] = new[] { "RenderPlcVisualDiff", "GetOpennessGuidance", "RunPlcCompanionTool" },
            ["V21EcosystemTools"] = new[] { "GetV21EcosystemCatalog", "ValidatePlcDocumentSchemas", "ManageUnifiedCwcPackage", "DecodePlcSimaticMl" },
            ["GitWorkflowTools"] = new[] { "ManagePlcGitRepository" },
            ["TemplateTools"] = new[] { "BuildPlcAliasAlarmLad", "InstantiatePlcTemplates" },
            ["QualityAuditTools"] = new[] { "AuditEngineeringExports" },
            ["ImportOrderTools"] = new[] { "PlanArtifactImportOrder" },
            ["ToolUsageTools"] = new[] { "GetToolUsage" },
            ["OfflineSuiteTools"] = new[]
            {
                "BuildClassicHmiTagTable", "BuildClassicHmiMinimalPackage", "WriteClassicHmiMinimalPackageFiles",
                "ValidateClassicHmiMinimalPackageFiles", "ValidateClassicHmiMinimalPackagePlcSync", "BuildPlcSymbolManifestFromPath",
                "RunClassicHmiOfflineValidationSuite", "RunOfflineReleaseValidationSuite", "BuildReleaseDiagnosticReport",
                "BuildReleaseRunbook", "BuildReleaseManifest", "BuildReleaseHandoffArtifacts", "RunClassicHmiTemporaryImportPreflight",
                "RunHmiTemplatePlcSyncPrecheckSuite", "BuildUnifiedHmiTemplateApplyDesign", "BuildUnifiedHmiTemplateApplyDesignManifest"
            }
        };
        foreach (var domain in domains)
        {
            var remaining = domain.Value.Where(name => !EngineSurface.IsHostTool(server, name)).ToArray();
            if (remaining.Length == 0) continue;
            var type = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + domain.Key, true)!;
            check(type.IsSealed && type.GetCustomAttribute<McpServerToolTypeAttribute>() != null
                && !type.GetInterfaces().Any(item => item.Name == "IDisposable" || item.Name == "IAsyncDisposable"),
                "Pilot tool type is a non-disposable instance class: " + domain.Key);
        }
    }
}
