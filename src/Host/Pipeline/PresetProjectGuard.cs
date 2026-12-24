using System;
using System.IO;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.FoundationHost;

internal static class PresetProjectGuard
{
    internal static Error? Check(string tool, JsonObject arguments, string? boundProject = null, bool requireBound = false)
    {
        var context = HostConfiguration.CurrentOrNull;
        if (context != null && ReadOnlyBindingRefusal(context, tool, arguments, boundProject) is { } readOnly) return readOnly;
        if (context == null || !context.Presets.TryGetValue("expectedProjectFile", out var preset)) return null;
        boundProject ??= BoundProject(context);
        Error Refuse() => new Error("The target or bound project differs from --preset-project-file (" + preset + "). The server preset requires this project.",
            new PreconditionFailedDetails("server-project-preset", preset));
        string StringValue(JsonNode? node) => node is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : "";
        string Text(string key) => StringValue(arguments[key]);
        if (tool is "CallTool" or "PreviewToolCall")
            return Check(Text("name"), arguments["arguments"] as JsonObject ?? new JsonObject(), boundProject);
        if (tool is "RunReadOnlyToolBatch" or "PreviewToolBatch" && arguments["operations"] is JsonArray operations)
            foreach (var operation in operations)
                if (operation is JsonObject item && item["arguments"] is JsonObject input
                    && Check(StringValue(item["name"]), input, boundProject) is { } refusal) return refusal;
        bool write = requireBound || tool is "SaveProject" or "CloseProject"
            || ToolTaxonomy.IsWriteOperation(context.Catalog?.Find(tool)?.Classification?.Operation)
            || ToolTaxonomy.IsWriteOperation(ToolMetadata.Find(tool)?.Operation);
        if (write && (boundProject == null || !PresetProjectPath.Same(preset, boundProject))) return Refuse();
        bool execute = arguments["dryRun"] is JsonValue mode && mode.TryGetValue<bool>(out var dryRun) && !dryRun;
        string? target = null;
        switch (tool)
        {
            case "RetrieveProjectArchive":
                // Its existing-file preset cannot be the unknown project inside a new retrieval directory.
                return execute ? Refuse() : null;
            case "SaveProjectCopy":
                if (string.IsNullOrEmpty(boundProject) || !PresetProjectPath.Same(preset, boundProject)) return Refuse();
                target = Path.Combine(Text("newProjectPath"), Path.GetFileName(boundProject)); break;
            case "OpenProject":
                if (ParameterPresets.ReadOnlySecondary(tool, arguments))
                    return boundProject != null && PresetProjectPath.Same(preset, boundProject) ? null : Refuse();
                target = Text("path"); break;
            case "AttachOpenProject": target = Text("expectedProjectFile"); break;
            case "ConnectPortal":
                return boundProject != null && !PresetProjectPath.Same(preset, boundProject) ? Refuse() : null;
            case "BuildProjectScaffold":
                if (!execute) return null;
                JsonObject? spec;
                try { spec = arguments["spec"] as JsonObject
                    ?? (arguments["spec"] is JsonValue value && value.TryGetValue<string>(out var json) ? JsonNode.Parse(json) as JsonObject : null); }
                catch (System.Text.Json.JsonException) { /* swallow(parse-fallback): an invalid spec cannot establish the preset target. */ return Refuse(); }
                if (spec == null) return Refuse();
                try { target = GenerationProjectPath.CreationFile(HostConfiguration.ReleaseKey,
                    spec["directoryPath"] == null ? TiaMcp.Core.Protocol.Locations.DataLocations.Current.SystemTempDirectory
                        : StringValue(spec["directoryPath"]), StringValue(spec["projectName"])); }
                catch (ArgumentException) { /* swallow(parse-fallback): an invalid creation path cannot match the preset. */ return Refuse(); }
                break;
            case "CreateProject":
                try { target = GenerationProjectPath.CreationFile(HostConfiguration.ReleaseKey, Text("directoryPath"), Text("projectName")); }
                catch (ArgumentException) { /* swallow(parse-fallback): an invalid creation path cannot match the preset. */ return Refuse(); }
                break;
        }
        if (target != null) return PresetProjectPath.Same(preset, target) ? null : Refuse();
        return null;
    }

    private static string? BoundProject(HostSessionContext context) => (string?)context.Worker.Binding?["identity"]?["projectPath"]
        ?? (string?)context.Worker.Binding?["projectPath"];

    // The same refusal as in the worker, before an approval is requested. The worker decides everything that is not clear from the call.
    private static Error? ReadOnlyBindingRefusal(HostSessionContext context, string tool, JsonObject arguments, string? boundProject)
    {
        boundProject ??= BoundProject(context);
        var older = OlderProjectRules.Older(HostConfiguration.ReleaseKey, boundProject);
        if (older == null && !ProjectFileIdentity.IsLocalSession(boundProject)) return null;
        if (!OlderProjectRules.Saves(tool))
        {
            var metadata = ToolMetadata.Find(tool);
            var descriptor = context.Catalog?.Find(tool);
            string? operation = descriptor?.Classification?.Operation ?? metadata?.Operation;
            bool changes = ToolTaxonomy.IsWriteOperation(operation) || tool.StartsWith("Compile", StringComparison.Ordinal);
            bool sessionCommit = older == null && tool == "ManageMultiuserSession" && arguments["action"] is JsonValue multiuser
                && multiuser.TryGetValue<string>(out var multiuserAction) && multiuserAction == "commit";
            if (!changes || tool is "CloseProject" or "CreateProject" or "RetrieveProjectArchive" || tool == "ManageMultiuserSession" && !sessionCommit
                || metadata?.Domain is "Simulation" or "Online-Monitoring" or "Meta" or "Exports" or "Diagnostics") return null;
            // An omitted dryRun is a preview only where the tool declares it with that default; an unknown declaration is left to the worker.
            if (HostBehavior.IsPreview(arguments, descriptor == null || descriptor.DryRun.Present && descriptor.DryRun.Default)) return null;
            // Reflection reads unless allowWrite is set, as the worker decides it.
            if (tool is "InvokeObject" or "InvokeService"
                && !(arguments["allowWrite"] is JsonValue allow && allow.TryGetValue<bool>(out var allowWrite) && allowWrite)) return null;
            if (arguments["action"] is JsonValue value && value.TryGetValue<string>(out var action)
                && (OlderProjectRules.ExportAction(action) || WriteStages.IsReadAction(tool, action) || action == "showInEditor")) return null;
        }
        return older != null
            ? new Error(OlderProjectRules.Refusal(older, HostConfiguration.ReleaseKey, tool),
                new PreconditionFailedDetails(OpennessRefusals.ProjectVersionRequired, null))
            : new Error(LocalSessionRules.Refusal(tool), new PreconditionFailedDetails(LocalSessionRules.ReadOnlyCondition, null));
    }

    // The session and project replies name the limit while such a project is bound.
    internal static JsonNode WithOlderProject(string tool, JsonNode body, string release, string? boundProject)
    {
        if (tool is not ("GetSessionState" or "GetProjectInfo" or "AttachOpenProject") || (bool?)body["ok"] != true
            || (OlderProjectRules.Older(release, boundProject) is { } older ? OlderProjectRules.State(older, release)
                : ProjectFileIdentity.IsLocalSession(boundProject) ? LocalSessionRules.State : null) is not { } state) return body;
        return EnvelopeMutation.AddWarning(body, new Warning(WarningCode.NativeCapabilityLimit, state,
            new System.Collections.Generic.Dictionary<string, System.Text.Json.JsonElement>()));
    }

    internal static Error? AfterBinding(string tool)
        => tool is "ConnectPortal" or "AttachOpenProject" or "OpenProject"
            ? Check(tool == "ConnectPortal" ? tool : "", new JsonObject(), requireBound: tool != "ConnectPortal") : null;
}
