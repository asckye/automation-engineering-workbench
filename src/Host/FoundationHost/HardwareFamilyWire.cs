using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.FoundationHost;

internal static partial class HardwareFamilyWire
{
    private static bool Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out _);
    private static bool Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out _);
    private static bool Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out _);
    private static bool True(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    private static bool False(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && !flag;
    private static bool Any(JsonNode? node) => true;
    private static bool Object(JsonNode? node) => node is JsonObject;
    private static bool OptionalText(JsonNode? node) => node == null || Text(node);
    private static bool OptionalNumber(JsonNode? node) => node == null || Number(node);
    private static bool OptionalFlag(JsonNode? node) => node == null || Flag(node);
    private static bool OptionalObject(JsonNode? node) => node == null || node is JsonObject;
    private static bool Texts(JsonNode? node) => node is JsonArray items && items.All(Text);
    private static bool Objects(JsonNode? node) => node is JsonArray items && items.All(Object);
    private static bool Description(JsonNode? node) => node == null || node is JsonObject row
        && Text(row["Name"]) && row["Attributes"] is JsonArray attributes
        && attributes.All(a => a is JsonObject && Text(a["Name"]));
    // The cached project binding of SessionCallbackPrimitives.Snapshot: exactly these five members.
    private static bool Binding(JsonNode? node) => node is JsonObject binding && binding.Count == 5
        && binding.ContainsKey("identity") && (binding["identity"] is null or JsonObject)
        && binding.ContainsKey("fault") && (binding["fault"] == null || Text(binding["fault"]))
        && Flag(binding["instanceReserved"]) && Flag(binding["verifiedLive"]) && Text(binding["note"]);

    // Cache one predicate per reply type. SecurityResult and OptionalProductReply share the Step shape.
    private static readonly Func<JsonNode?, bool> Step = Contract(typeof(HardwareAddressingReply));
    private static readonly Func<JsonNode?, bool> PlcB5 = Contract(typeof(PlcB5Reply),
        (nameof(PlcB5Reply.Blocks), node => node == null || node is JsonArray blocks && blocks.All(B5Block)),
        (nameof(PlcB5Reply.Events), node => node is JsonArray events && events.All(B5Event)),
        (nameof(PlcB5Reply.Failure), SoftwareFailure));
    private static readonly Func<JsonNode?, bool> VersionControl = Contract(typeof(VersionControlResult));
    private static readonly Func<JsonNode?, bool> Online = Contract(typeof(OnlineReply));
    private static readonly Func<JsonNode?, bool> PlcSoftware = Contract(typeof(PlcSoftwareReply),
        (nameof(PlcSoftwareReply.Failure), SoftwareFailure));
    private static readonly Func<JsonNode?, bool> Hmi = Contract(typeof(HmiReply));
    private static readonly Func<JsonNode?, bool> Library = Contract(typeof(LibraryReply));
    private static readonly Func<JsonNode?, bool> OpennessReflection = Contract(typeof(OpennessReflectionReply));
    private static readonly Func<JsonNode?, bool> SeedHmi = Contract(typeof(PlcSeedHmiReply),
        (nameof(PlcSeedHmiReply.Failed), node => node == null || node is JsonArray failures && failures
            .All(f => Exactly(f, ("Path", OptionalText), ("Error", OptionalText)))));

    internal static Func<JsonNode?, bool> Contract(Type reply, params (string Name, Func<JsonNode?, bool> Valid)[] overrides)
    {
        var checks = overrides.ToDictionary(member => member.Name, member => member.Valid, StringComparer.Ordinal);
        var nullability = new NullabilityInfoContext();
        var members = reply.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0 && !p.IsDefined(typeof(JsonIgnoreAttribute)))
            .Select(p => (p.Name, checks.Remove(p.Name, out var valid) ? valid : MemberCheck(p, nullability)))
            .ToArray();
        if (checks.Count != 0)
            throw new InvalidOperationException($"Unknown wire member on {reply.Name}: {string.Join(", ", checks.Keys)}");
        return node => Exactly(node, members);
    }

    private static Func<JsonNode?, bool> MemberCheck(PropertyInfo property, NullabilityInfoContext nullability)
    {
        Type type = property.PropertyType;
        if (type == typeof(bool)) return Flag;
        if (type == typeof(bool?)) return OptionalFlag;
        if (type == typeof(int)) return Number;
        if (type == typeof(int?)) return OptionalNumber;
        if (type == typeof(object)) return Any;

        bool optional = nullability.Create(property).ReadState == NullabilityState.Nullable;
        if (type == typeof(string)) return optional ? OptionalText : Text;
        Type? element = type.GetElementType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            element = type.GenericTypeArguments[0];
        if (element == typeof(string) || type == typeof(IEnumerable<string>))
            return optional ? node => node == null || Texts(node) : Texts;
        if (element?.IsClass == true) return optional ? node => node == null || Objects(node) : Objects;
        if (element == null && !type.IsValueType && (!typeof(IEnumerable).IsAssignableFrom(type) || IsDictionary(type)))
            return optional ? OptionalObject : Object;
        throw new InvalidOperationException($"Unsupported wire type {type} on {property.DeclaringType?.Name}.{property.Name}.");
    }

    private static bool IsDictionary(Type type) => typeof(IDictionary).IsAssignableFrom(type) || type.GetInterfaces().Append(type)
        .Where(i => i.IsGenericType).Select(i => i.GetGenericTypeDefinition())
        .Any(i => i == typeof(IDictionary<,>) || i == typeof(IReadOnlyDictionary<,>));

    private static bool SoftwareFailure(JsonNode? node) => node == null || Exactly(node, ("Code", Text), ("Message", Text),
        ("Candidates", values => values == null || Texts(values)), ("Evidence", Object));

    private static bool B5Block(JsonNode? node) => Exactly(node, ("Name", OptionalText), ("TypeName", OptionalText),
        ("Namespace", OptionalText), ("ProgrammingLanguage", OptionalText), ("MemoryLayout", OptionalText),
        ("IsConsistent", OptionalFlag), ("HeaderName", OptionalText), ("ModifiedDate", OptionalText),
        ("IsKnowHowProtected", OptionalFlag), ("Attributes", values => values == null || values is JsonArray attributes
            && attributes.All(a => Exactly(a, ("Name", Text), ("AccessMode", OptionalText), ("Value", Any)))), ("Description", OptionalText));

    private static bool B5Event(JsonNode? node) => Exactly(node, ("Kind", Text), ("Stage", Text), ("State", OptionalText),
        ("ChangesProject", Flag), ("Directory", Text), ("Name", Text), ("Value", Any));

    // An object with exactly these members, each valid. WorkerJson writes every member, nulls included.
    private static bool Exactly(JsonNode? node, params (string Name, Func<JsonNode?, bool> Valid)[] members)
        => node is JsonObject reply && reply.Count == members.Length && members
            .All(member => reply.ContainsKey(member.Name) && member.Valid(reply[member.Name]));

    // The created device of HardwareDevices.HardwareCreate*Device*: null, or its name only.
    private static bool CreatedDevice(JsonNode? node) => node == null || Exactly(node, ("Name", Text));

    private static string? Request(JsonObject arguments, string field)
        => arguments["request"] is JsonObject request && request[field] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // SecurityWorker.ExecuteHardwareSecurity: the PUT/GET replies are the dictionaries of PutGetAccess.GetPutGetAccess and
    // HardwareSecurityAdapter.SetPutGetAccess; the two managed operations return a SecurityResult step.
    private static bool HardwareSecurity(string? operation, JsonNode? reply) => operation switch
    {
        "GetPlcPutGetAccess" => Exactly(reply, ("found", False), ("message", Text))
            || Exactly(reply, ("found", False), ("device", Text), ("message", Text))
            || Exactly(reply, ("found", False), ("failureCode", Text), ("mayHaveChanged", False), ("message", Text))
            || Exactly(reply, ("found", False), ("failureCode", Text), ("mayHaveChanged", False), ("device", Text), ("message", Text))
            || Exactly(reply, ("found", False), ("failureCode", Text), ("mayHaveChanged", False), ("device", Text),
                ("message", Text), ("nativeMessage", Text))
            || Exactly(reply, ("found", True), ("device", Text), ("deviceItem", Text), ("attributeName", Text), ("enabled", Flag), ("rawValue", Text)),
        "SetPlcPutGetAccess" => Exactly(reply, ("ok", False), ("failureCode", Text), ("message", Text))
            || Exactly(reply, ("ok", False), ("failureCode", Text), ("device", Text), ("message", Text))
            || Exactly(reply, ("ok", False), ("failureCode", Text), ("mayHaveChanged", False), ("device", Text), ("message", Text))
            || Exactly(reply, ("ok", False), ("failureCode", Text), ("mayHaveChanged", False), ("device", Text),
                ("message", Text), ("nativeMessage", Text))
            || Exactly(reply, ("ok", False), ("failureCode", Text), ("mayHaveChanged", False), ("message", Text))
            || Exactly(reply, ("ok", True), ("dryRun", True), ("mayHaveChanged", False), ("writeOutcomeKnown", True),
                ("device", Text), ("attributeName", Text), ("before", Flag), ("requestedValue", Flag), ("message", Text))
            || Exactly(reply, ("ok", False), ("mayHaveChanged", True), ("writeOutcomeKnown", False), ("device", Text), ("attributeName", Text),
                    ("message", Text))
            || Exactly(reply, ("ok", Flag), ("mayHaveChanged", True), ("writeOutcomeKnown", Flag), ("device", Text), ("deviceItem", Text),
                ("attributeName", Text), ("before", Text), ("after", Text), ("note", Text)),
        "ManagePlcProtection" or "ManageWatchForceTableWebAccess" => Step(reply),
        _ => false,
    };

    // PlcWorker/WorkerProjectScaffold.Execute, per primitive kind; ProjectLifecyclePortService reads each as its response type.
    private static bool Scaffold(string? kind, JsonNode? reply) => kind switch
    {
        "connect" or "createProject" or "save" or "lad" or "sclImport" or "sclGenerate" => Exactly(reply, ("Message", Text), ("Meta", Object)),
        "addDevice" => Exactly(reply, ("Ok", Flag), ("DeviceName", Text), ("Family", Text), ("MlfbUsed", OptionalText), ("VersionUsed", OptionalText),
            ("Attempts", node => node == null || Texts(node)), ("Error", OptionalText), ("Message", Text), ("Meta", Object)),
        "compile" => Exactly(reply, ("State", Text), ("ErrorCount", OptionalNumber), ("WarningCount", OptionalNumber), ("Errors", Texts),
            ("Warnings", Texts), ("Info", Texts), ("RawMessages", Texts), ("Message", Text), ("Meta", Object)),
        "hmiInfo" => Exactly(reply, ("Name", OptionalText), ("ProgramType", OptionalText), ("Screens", node => node == null || node is JsonArray),
            ("Message", Text), ("Meta", Object)),
        // HmiDescribe of EnsureUnifiedHmiConnection with the scaffold's Meta.
        "hmiConnect" => Exactly(reply, ("Meta", Object), ("Message", OptionalText), ("ObjectKind", OptionalText), ("ObjectPath", OptionalText),
            ("TypeName", OptionalText), ("Members", node => node == null || node is JsonArray)),
        // HmiMessage of the Unified HMI step tools.
        "hmiScreen" or "hmiDesign" or "hmiTag" => Exactly(reply, ("Message", OptionalText), ("Meta", Object)),
        _ => false,
    };

    internal static void Validate(string operation, JsonNode? reply) => Validate(operation, new JsonObject(), reply);

    internal static void Validate(string operation, JsonObject arguments, JsonNode? reply)
    {
        string name = operation[(operation.LastIndexOf('.') + 1)..];
        bool valid = name switch {
            "ExecutePlcSimAdvanced" => reply is JsonObject simulation && Flag(simulation["Ok"])
                && Text(simulation["Message"]) && simulation["Data"] is JsonObject
                && simulation["Meta"] is JsonObject simulationMeta && Flag(simulationMeta["success"])
                && !simulation.ContainsKey("OutcomeUnknown"),
            "HardwareDescribeDeviceAt" or "HardwareDescribeItemAt" => Description(reply),
            "HardwareDescribeDevices" => reply is JsonArray devices && devices.All(d => d != null && Description(d)),
            "HardwareReadItemTree" or "HardwareCreateDevice" or "HardwareProbeConnectDeviceNodesToSubnet" => Text(reply),
            "HardwareReadPlcNames" => reply is JsonArray names && names.All(Text),
            "HardwareLegacySearchInstalledGsdDevices" or "HardwareLegacySearchHardwareCatalog" => reply is JsonArray catalog
                && catalog.All(c => c is JsonObject && Text(c["TypeIdentifier"])),
            // HardwareDevices.HardwareCreateGsdDevice/HardwareCreateCatalogDevice and HardwareCreateDeviceFallback, member for member.
            "HardwareCreateGsdDevice" or "HardwareCreateCatalogDevice" => Exactly(reply, ("Device", CreatedDevice), ("Candidate", OptionalObject),
                ("Candidates", Objects), ("Attempts", Texts), ("Error", OptionalText)),
            "HardwareCreateDeviceFallback" => Exactly(reply, ("Device", CreatedDevice), ("MlfbUsed", OptionalText), ("VersionUsed", OptionalText),
                ("Attempts", Texts), ("Error", OptionalText)),
            "HardwareLegacyDumpDeviceAttributes" => reply is JsonObject attributes && Flag(attributes["found"]),
            "HardwareReadPlugLocations" => reply == null || reply is JsonObject slots && slots["free"] is JsonArray
                && slots["occupied"] is JsonArray,
            "HardwarePlugModule" => reply is JsonObject module && Flag(module["Ok"]) && Text(module["Message"])
                && Flag(module["MayHaveChanged"]) && Flag(module["OutcomeUnknown"])
                && (!(bool)module["OutcomeUnknown"]! || (bool)module["MayHaveChanged"]!),
            "HardwareGetDeviceItemNetworkInfo" => reply == null || reply is JsonArray network
                && network.All(a => a is JsonObject && Text(a["Name"]))
                || Exactly(reply, ("failureCode", code => Text(code) && (string?)code == "PROJECT_NOT_BOUND"), ("message", Text)),
            "HardwareGetProjectTopology" => reply is JsonObject topology && (Text(topology["failureCode"])
                || Number(topology["deviceCount"]) && topology["devices"] is JsonArray),
            "ReadHardwareOwnerCandidates" or "ReadHardwareWhitelistedServices" => reply is JsonObject probe
                && probe["Lines"] is JsonArray lines && lines.All(Text),
            "ExportHardwareAml" => reply is JsonObject export && Flag(export["Success"]) && Text(export["State"])
                && Text(export["FilePath"]) && Number(export["ErrorCount"]) && Number(export["WarningCount"]),
            // Values that the shared port services read directly (ProjectLifecyclePortService, EngineeringServicesPortService);
            // the engine serves the same services in process. Each operation keeps its one exact shape.
            "EnsureOpennessUserGroup" or "ArchiveSaveProjectCopy" or "ReadEngineeringTransaction" => Flag(reply),
            "BeginEngineeringTransaction" => reply is JsonValue scope && scope.TryGetValue<string>(out var id) && id.Length > 0,
            "CommitEngineeringTransaction" or "DisposeEngineeringTransaction" => reply == null,
            "ReadProjectLifecycleBinding" => Binding(reply),
            "ExecuteHardwareSecurity" => HardwareSecurity(Request(arguments, "Operation"), reply),
            "ExecuteProjectScaffoldPrimitive" => Scaffold(Request(arguments, "Kind"), reply),
            // Contract replies of the ported families without step members, as WorkerJson writes them.
            "ExecutePlcB5" => PlcB5(reply),
            "ExecuteVersionControl" or "ExecuteTeamcenter" => VersionControl(reply),
            "ExecuteSivarc" or "ExecuteStartdrive" or "ExecuteDcc" or "ExecuteSafety" or "ExecuteSafetyValidation"
                or "ExecuteOptionalProduct" or "ExecuteEngineeringServices" or "ReadPortalInfo" or "ConnectIsolatedPortal"
                or "ArchiveSavedProject" or "RetrieveProjectArchive" or "ExecuteMultiuserSession" or "ValidateAutomationContext"
                or "ReadProjectProtection" or "ExecuteProjectUsers" or "ExecuteCertificate" or "ExecuteSecurityDeep" or "ExecuteDeviceUsers"
                or "HardwareLegacySetDeviceItemAttribute" or "HardwareLegacySetCpuCommonSettings" or "HardwareManageHardwareObject"
                or "HardwareReadCommunicationConnections" or "HardwareManageCommunicationConnection" or "HardwareExchangeSystemDiagnosticsSettings"
                or "HardwareReadHardwareFeatures" or "HardwareManageDeviceServiceObjects" or "HardwareManageHardwareUtilities"
                or "HardwareManageDeviceUserGroup" or "HardwareReadIoSystems" or "HardwareManageIoSystem" or "HardwareReadNetworkDomains"
                or "HardwareManageNetworkDomain" or "HardwareReadTransferAreas" or "HardwareManageTransferArea" or "HardwareReadDeviceItemChannels"
                or "HardwareUpdateDeviceItemChannel" or "HardwareManagePortInterconnection" or "HardwareEnsureSubnet"
                or "HardwareAttachDeviceNodeToSubnet" or "ImportHardwareAml" => Step(reply),
            "ExecuteOnline" => Online(reply),
            "ExecutePlcOrganisation" => PlcSoftware(reply),
            "ExecuteHmi" or "ExecuteUnified" or "ExecuteUnifiedHmi" or "ExecuteUnifiedHmiMetadata" or "ReleaseUnifiedReadCursor" => Hmi(reply),
            "ExecuteLibrary" => Library(reply),
            "ExecuteOpennessReflection" => OpennessReflection(reply),
            "SeedReferenceHmi" => SeedHmi(reply),
            _ => false
        };
        if (!valid) throw new IOException("Malformed hardware worker reply; session stopped: " + operation);
    }
}
