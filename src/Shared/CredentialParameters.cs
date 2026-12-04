using System;
using TiaMcp.Adapters.Contracts;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CredentialField = (string Pointer, string Value, bool Batch, string Tool, string Action, string Field);

namespace TiaOpenness.Shared;

internal static class CredentialParameters
{
    private static readonly Dictionary<string, string[]> ToolsByField = new(StringComparer.Ordinal)
    {
        ["password"] = ["CompilePlcDiagnostics", "CompilePlcSoftware", "ConnectOnlinePlc", "DownloadPlc", "GetPlcBlockFingerprints",
            "UploadStationFromPlc", "UploadDeviceParameters", "ManagePlcBlockProtection", "ManagePlcBlockWriteProtection", "ManagePlcCertificate",
            "ManagePlcProtection", "ManageDeviceUsers", "ManageProjectUserManagement", "ManagePlcSafety", "ManageHardwareUtilities",
            "ManageDriveSecurity", "ManageTeamcenterConnection", "ManageSinumerikArchive", "GetPlcWebVars", "WritePlcWebVars",
            "GetPlcWebDiagnostics", "SetPlcWebOperatingMode"],
        ["moduleAccessPassword"] = ["DownloadPlc"],
        ["blockBindingPassword"] = ["DownloadPlc"],
        ["masterSecretPassword"] = ["DownloadPlc"],
        ["umacPassword"] = ["OpenProject", "RetrieveProjectArchive"],
        ["currentPassword"] = ["ManageCfcChartProtection"],
        ["newPassword"] = ["ManagePlcBlockWriteProtection", "ManagePlcProtection"],
        ["serverPassword"] = ["ManageUmcUsers"]
    };
    internal static IEnumerable<(string Tool, string Field)> Pairs => ToolsByField.SelectMany(entry =>
        entry.Value.Select(tool => (tool, entry.Key)));
    private static readonly HashSet<string> Tools = new(Pairs.Select(pair => pair.Tool), StringComparer.Ordinal);
    private static readonly Regex NamePattern = new(@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant);
    internal static IReadOnlyCollection<string> Names => ToolsByField.Keys;
    internal static bool IsCredential(string tool, string field) => ToolsByField.TryGetValue(field, out var tools) && tools.Contains(tool);
    internal static bool IsValidName(string? name) => name != null && NamePattern.IsMatch(name);
    internal static bool AcceptsReferences(string tool) => Tools.Contains(tool);

    private const string ReferenceHint = "Or pass workbench:<name>; the value is then typed in the Workbench approval card and never passes through the AI.";

    internal static string Describe(string tool, string field, string description) =>
        !IsCredential(tool, field) || description.EndsWith(ReferenceHint, StringComparison.Ordinal) ? description
        : description.Length == 0 ? ReferenceHint : description + " " + ReferenceHint;

    internal static void DescribeFields(string tool, JsonObject schema)
    {
        if (!AcceptsReferences(tool) || schema["properties"] is not JsonObject properties) return;
        foreach (var name in Names)
            if (properties[name] is JsonObject field && (string?)field["description"] is string description && IsCredential(tool, name))
                field["description"] = Describe(tool, name, description);
    }

    private static IEnumerable<CredentialField> Fields(string tool, JsonElement args, string path, bool batch = false)
    {
        if (args.ValueKind != JsonValueKind.Object) yield break;
        IEnumerable<CredentialField> Forward(JsonElement call, string prefix, bool inBatch)
            => call.ValueKind == JsonValueKind.Object && call.TryGetProperty("name", out var target) && target.ValueKind == JsonValueKind.String
                && call.TryGetProperty("arguments", out var nested) ? Fields(target.GetString()!, nested, prefix + "/arguments", inBatch) : [];
        if (tool is "CallTool" or "PreviewToolCall")
        {
            foreach (var field in Forward(args, path, batch)) yield return field;
        }
        else if (tool is "PreviewToolBatch" or "RunReadOnlyToolBatch")
        {
            if (!args.TryGetProperty("operations", out var operations) || operations.ValueKind != JsonValueKind.Array) yield break;
            int index = 0;
            foreach (var operation in operations.EnumerateArray())
                foreach (var field in Forward(operation, path + "/operations/" + index++, true)) yield return field;
        }
        else if (AcceptsReferences(tool))
        {
            string action = args.TryGetProperty("action", out var operation) && operation.ValueKind == JsonValueKind.String ? operation.GetString()! : "";
            foreach (var field in args.EnumerateObject())
                if (IsCredential(tool, field.Name) && field.Value.ValueKind == JsonValueKind.String)
                    yield return (path + "/" + field.Name, field.Value.GetString()!, batch, tool, action, field.Name);
        }
    }

    internal static string? VaultPointer(string tool, JsonElement args, string path) =>
        Fields(tool, args, path).FirstOrDefault(field => field.Value.StartsWith("vault:", StringComparison.Ordinal)).Pointer;

    internal static (string Pointer, string Name)[] References(string tool, JsonElement args, string path = "")
    {
        var references = ReadReferences(tool, args, path, out var error);
        if (error != null) throw error;
        return references;
    }

    internal static bool OnlyReferencedFields(JsonNode? details, IEnumerable<string> pointers)
    {
        bool Referenced(JsonNode? field) => field is JsonValue value && value.TryGetValue<string>(out var name)
            && pointers.Contains(name.StartsWith("/", StringComparison.Ordinal) ? name : "/" + name, StringComparer.Ordinal);
        return Referenced(details?["parameter"]) && (details?["parameters"] is not JsonArray fields || fields.All(Referenced));
    }

    internal static (string Pointer, string Name)[] ReadReferences(string tool, JsonElement args, string path, out ArgumentException? error,
        Action<string, string, string, string>? validateAction = null)
    {
        const string prefix = "workbench:";
        List<(string, string)>? references = null;
        error = null;
        foreach (var field in Fields(tool, args, path))
        {
            if (!field.Value.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string name = field.Value.Substring(prefix.Length);
            if (!IsValidName(name) || field.Batch)
            {
                error = ArgumentRefusal.WithParameter(field.Batch ? "Workbench credentials require individual approval; call the tool directly."
                    : "Invalid Workbench credential reference name.", field.Pointer);
                return [];
            }
            try { validateAction?.Invoke(field.Tool, field.Action, field.Field, field.Value); }
            catch (ArgumentException refusal)
            {
                error = ArgumentRefusal.WithParameter(ArgumentRefusal.WithoutParameterSuffix(refusal.Message, refusal.ParamName), field.Pointer);
                return [];
            }
            (references ??= []).Add((field.Pointer, name));
        }
        return references?.ToArray() ?? [];
    }
}
