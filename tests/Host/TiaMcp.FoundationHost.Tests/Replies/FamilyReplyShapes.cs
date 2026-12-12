using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.PlcWorker;

namespace TiaMcp.FoundationHost.Tests;

// The documented reply shape of each family reply type, as the worker writes it (WorkerJson), and the request arguments
// the host sees with it. Contract types are instantiated and serialized; the few untyped replies are written out here.
internal static class FamilyReplyShapes
{
    // Family operations whose reply is checked against the request elsewhere, with the reason.
    internal static readonly IReadOnlyDictionary<string, string> Reviewed = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    private static readonly JsonObject NoArguments = new();

    internal static IReadOnlyList<(JsonObject Arguments, JsonNode? Reply)> For(string operation, string returnType)
    {
        string name = operation[(operation.IndexOf('.') + 1)..];
        if (Untyped(operation) is { } untyped) return untyped;
        if (name is "ReadHardwareAddressing" or "UpdateHardwareAddress")
            return One(Serialize(new HardwareAddressingReply { Message = "fixture", Meta = new() {
                ["tool"] = name == "ReadHardwareAddressing" ? "GetDeviceAddressing" : "SetDeviceAddress", ["success"] = true } }));
        return returnType switch
        {
            "System.Boolean" => new[] { (NoArguments, (JsonNode?)JsonValue.Create(true)), (NoArguments, (JsonNode?)JsonValue.Create(false)) },
            "System.String" => One(JsonValue.Create("fixture")),
            "System.Void" => One(null),
            "System.String[]" or "System.Collections.Generic.List<System.String>" => One(new JsonArray("fixture")),
            _ => Contract(returnType) is { } sample ? One(sample) : Array.Empty<(JsonObject, JsonNode?)>(),
        };
    }

    private static IReadOnlyList<(JsonObject, JsonNode?)> One(JsonNode? reply) => new[] { (NoArguments, reply) };

    internal static JsonObject Serialize(object reply) => JsonNode.Parse(WorkerJson.Serialize(reply))!.AsObject();

    // A contract type instantiated with its defaults; a null string member becomes "" and an empty Meta dictionary gets the
    // positive legacy success sample. Collections of contract types get one such element.
    private static JsonNode? Contract(string typeName)
    {
        string element = typeName;
        bool list = false;
        foreach (string wrapper in new[] {
                "System.Collections.Generic.List<", "System.Collections.Generic.IReadOnlyList<", "System.Collections.Generic.IEnumerable<" })
            if (typeName.StartsWith(wrapper, StringComparison.Ordinal)) { element = typeName[wrapper.Length..^1]; list = true; }
        if (element.EndsWith("[]", StringComparison.Ordinal)) { element = element[..^2]; list = true; }
        var type = typeof(ReleaseToolFamilies).Assembly.GetType(element, false);
        if (type == null || type.GetConstructor(Type.EmptyTypes) == null) return null;
        object instance = Populate(Activator.CreateInstance(type)!);
        var json = JsonNode.Parse(WorkerJson.Serialize(instance));
        return list ? new JsonArray(json) : json;
    }

    internal static object Populate(object instance)
    {
        foreach (var property in instance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0))
        {
            if (property.PropertyType == typeof(string) && property.GetValue(instance) == null) property.SetValue(instance, "");
            if (property.Name == "Meta" && typeof(IDictionary).IsAssignableFrom(property.PropertyType))
            {
                if (property.GetValue(instance) is not IDictionary meta)
                {
                    meta = (IDictionary)Activator.CreateInstance(property.PropertyType)!;
                    property.SetValue(instance, meta);
                }
                if (meta.Count == 0) meta["success"] = true;
            }
        }
        return instance;
    }

    // Untyped replies (object, JsonObject or Dictionary<string, object?> in the handler signature), written out from their producers.
    private static IReadOnlyList<(JsonObject, JsonNode?)>? Untyped(string operation)
    {
        JsonObject Request(string field, string value) => new() { ["request"] = new JsonObject { [field] = value } };
        JsonNode? Parse(string json) => JsonNode.Parse(json);
        switch (operation)
        {
            // OnlineChannels/Simulation/PlcSimAdvancedAdapter.cs: Ok, Message, Data and Meta, never OutcomeUnknown.
            case "runtime-channels.ExecutePlcSimAdvanced":
                return One(Parse("{\"Ok\":true,\"Message\":\"m\",\"Data\":{},\"Meta\":{\"success\":true}}"));
            // HardwareDevices.cs:818-827 and :1023-1027: the created device's name only, the candidates and the attempted identifiers.
            case "hardware-devices.HardwareCreateCatalogDevice" or "hardware-devices.HardwareCreateGsdDevice":
                return new[]
                {
                    (NoArguments,
                            Parse("{\"Device\":{\"Name\":\"PLC_1\"},\"Candidate\":{\"TypeIdentifier\":\"t\"},\"Candidates\":[{\"TypeIdentifier\":\"t\"}]," +
                                "\"Attempts\":[\"t\"],\"Error\":null}")),
                    (NoArguments, Parse("{\"Device\":null,\"Candidate\":null,\"Candidates\":[],\"Attempts\":[],\"Error\":\"e\"}")),
                };
            case "hardware-devices.HardwareCreateDeviceFallback":
                return new[]
                {
                    (NoArguments,
                            Parse("{\"Device\":{\"Name\":\"PLC_1\"},\"MlfbUsed\":\"6ES7\",\"VersionUsed\":\"V3.0\",\"Attempts\":[\"6ES7\"],\"Error\":null}")),
                    (NoArguments, Parse("{\"Device\":null,\"MlfbUsed\":null,\"VersionUsed\":null,\"Attempts\":[],\"Error\":\"e\"}")),
                };
            case "hardware-devices.HardwareLegacyDumpDeviceAttributes": return One(Parse("{\"found\":false}"));
            case "hardware-devices.HardwareReadPlugLocations": return new[] {
                (NoArguments, Parse("{\"free\":[],\"occupied\":[]}")), (NoArguments, (JsonNode?)null) };
            case "hardware-network.HardwareGetProjectTopology":
                return new[] { (NoArguments, Parse("{\"deviceCount\":0,\"devices\":[]}")), (NoArguments, Parse("{\"failureCode\":\"NO_PROJECT\"}")) };
            case "hardware-network.HardwareGetDeviceItemNetworkInfo":
                return new[]
                {
                    (NoArguments, Contract("System.Collections.Generic.List<TiaMcp.Adapters.Contracts.HardwareNetworkAttribute>")),
                    (NoArguments, Parse("[{\"Name\":\"Address\"}]")),
                    (NoArguments, Parse("{\"failureCode\":\"PROJECT_NOT_BOUND\",\"message\":\"No project open.\"}")),
                    (NoArguments, (JsonNode?)null),
                };
            // SessionCallbackPrimitives.Snapshot.
            case "project-lifecycle.ReadProjectLifecycleBinding":
                return One(Parse("{\"identity\":null,\"fault\":null,\"instanceReserved\":false,\"verifiedLive\":false,\"note\":\"n\"}"));
            // SecurityWorker.ExecuteHardwareSecurity: PUT/GET replies are dictionaries; the two managed operations return SecurityResult.
            case "project-security.ExecuteHardwareSecurity":
                return new[]
                {
                    (Request("Operation", "GetPlcPutGetAccess"), Parse("{\"found\":false,\"message\":\"No project open.\"}")),
                    (Request("Operation", "GetPlcPutGetAccess"), Parse("{\"found\":false,\"device\":\"PLC_1\",\"message\":\"m\"}")),
                    (Request("Operation", "GetPlcPutGetAccess"),
                            Parse("{\"found\":true,\"device\":\"PLC_1\",\"deviceItem\":\"CPU\",\"attributeName\":\"a\",\"enabled\":true," +
                                "\"rawValue\":\"True\"}")),
                    (Request("Operation", "SetPlcPutGetAccess"), Parse("{\"ok\":false,\"failureCode\":\"PROJECT_NOT_BOUND\",\"message\":\"m\"}")),
                    (Request("Operation", "SetPlcPutGetAccess"), Parse("{\"ok\":false,\"failureCode\":\"NOT_FOUND\",\"device\":\"PLC_1\",\"message\":\"m\"}")),
                    (Request("Operation", "SetPlcPutGetAccess"),
                            Parse("{\"ok\":false,\"mayHaveChanged\":true,\"writeOutcomeKnown\":false,\"device\":\"PLC_1\",\"attributeName\":\"a\"," +
                                "\"message\":\"m\"}")),
                    (Request("Operation", "SetPlcPutGetAccess"),
                            Parse("{\"ok\":true,\"mayHaveChanged\":true,\"writeOutcomeKnown\":true,\"device\":\"PLC_1\",\"deviceItem\":\"CPU\"," +
                                "\"attributeName\":\"a\",\"before\":\"False\",\"after\":\"True\",\"note\":\"n\"}")),
                    (Request("Operation", "ManagePlcProtection"),
                            (JsonNode?)Serialize(new SecurityResult { Message = "fixture", Meta = new() { ["success"] = true } })),
                    (Request("Operation", "ManageWatchForceTableWebAccess"),
                            (JsonNode?)Serialize(new SecurityResult { Message = "fixture", Meta = new() { ["success"] = true } })),
                };
            // PlcWorker/WorkerProjectScaffold.cs Execute, per primitive kind.
            case "project-lifecycle.ExecuteProjectScaffoldPrimitive":
                var rows = new List<(JsonObject, JsonNode?)>();
                foreach (string kind in new[] { "connect", "createProject", "save", "lad", "sclImport", "sclGenerate" })
                    rows.Add((Request("Kind", kind), Parse("{\"Message\":\"m\",\"Meta\":{\"success\":true}}")));
                rows
                    .Add((Request("Kind", "addDevice"),
                            Parse("{\"Ok\":true,\"DeviceName\":\"PLC_1\",\"Family\":\"S7-1500\",\"MlfbUsed\":\"6ES7\",\"VersionUsed\":\"V3.0\"," +
                                "\"Attempts\":[\"6ES7\"],\"Error\":null,\"Message\":\"m\",\"Meta\":{\"success\":true}}")));
                rows
                    .Add((Request("Kind", "compile"),
                            Parse("{\"State\":\"Success\",\"ErrorCount\":0,\"WarningCount\":0,\"Errors\":[],\"Warnings\":[],\"Info\":[]," +
                                "\"RawMessages\":[],\"Message\":\"m\",\"Meta\":{\"success\":true}}")));
                rows
                    .Add((Request("Kind", "hmiInfo"),
                            Parse("{\"Name\":\"HMI_RT_1\",\"ProgramType\":\"Unified\",\"Screens\":[],\"Message\":\"m\",\"Meta\":{\"success\":true}}")));
                rows
                    .Add((Request("Kind", "hmiConnect"),
                            Parse("{\"Meta\":{\"success\":true},\"Message\":\"m\",\"ObjectKind\":null,\"ObjectPath\":null,\"TypeName\":null," +
                                "\"Members\":null}")));
                foreach (string kind in new[] { "hmiScreen", "hmiDesign", "hmiTag" })
                    rows.Add((Request("Kind", kind), Parse("{\"Message\":\"m\",\"Meta\":{\"success\":true}}")));
                return rows;
            default: return null;
        }
    }
}
