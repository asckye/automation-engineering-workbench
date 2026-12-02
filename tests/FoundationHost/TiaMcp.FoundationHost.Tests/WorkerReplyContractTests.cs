using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.FoundationHost.Tests;
using TiaMcp.PlcWorker;
using Xunit;

public sealed class WorkerReplyContractTests
{
    private static readonly string[] Samples = { "null", "\"\"", "\"x\"", "0", "1", "true", "false", "{}", "[]", "[\"x\"]", "[{}]", "[1]" };

    public static TheoryData<string, Type> Operations()
    {
        var rows = new TheoryData<string, Type>
        {
            { "ExecutePlcB5", typeof(PlcB5Reply) },
            { "ExecuteVersionControl", typeof(VersionControlResult) },
            { "ExecuteTeamcenter", typeof(VersionControlResult) },
            { "ExecuteOnline", typeof(OnlineReply) },
            { "ExecutePlcOrganisation", typeof(PlcSoftwareReply) },
            { "ExecuteHmi", typeof(HmiReply) },
            { "ExecuteUnified", typeof(HmiReply) },
            { "ExecuteUnifiedHmi", typeof(HmiReply) },
            { "ExecuteUnifiedHmiMetadata", typeof(HmiReply) },
            { "ReleaseUnifiedReadCursor", typeof(HmiReply) },
            { "ExecuteLibrary", typeof(LibraryReply) },
            { "ExecuteOpennessReflection", typeof(OpennessReflectionReply) },
            { "SeedReferenceHmi", typeof(PlcSeedHmiReply) },
            { "ManagePlcProtection", typeof(HardwareAddressingReply) },
            { "ManageWatchForceTableWebAccess", typeof(HardwareAddressingReply) },
        };
        foreach (string name in new[] {
            "ExecuteSivarc", "ExecuteStartdrive", "ExecuteDcc", "ExecuteSafety", "ExecuteSafetyValidation",
            "ExecuteOptionalProduct", "ExecuteEngineeringServices", "ReadPortalInfo", "ConnectIsolatedPortal",
            "ArchiveSavedProject", "RetrieveProjectArchive", "ExecuteMultiuserSession", "ValidateAutomationContext",
            "ReadProjectProtection", "ExecuteProjectUsers", "ExecuteCertificate", "ExecuteSecurityDeep", "ExecuteDeviceUsers",
            "HardwareLegacySetDeviceItemAttribute", "HardwareLegacySetCpuCommonSettings", "HardwareManageHardwareObject",
            "HardwareReadCommunicationConnections", "HardwareManageCommunicationConnection",
            "HardwareExchangeSystemDiagnosticsSettings", "HardwareReadHardwareFeatures", "HardwareManageDeviceServiceObjects",
            "HardwareManageHardwareUtilities", "HardwareManageDeviceUserGroup", "HardwareReadIoSystems", "HardwareManageIoSystem",
            "HardwareReadNetworkDomains", "HardwareManageNetworkDomain", "HardwareReadTransferAreas",
            "HardwareManageTransferArea", "HardwareReadDeviceItemChannels", "HardwareUpdateDeviceItemChannel",
            "HardwareManagePortInterconnection", "HardwareEnsureSubnet", "HardwareAttachDeviceNodeToSubnet", "ImportHardwareAml",
        }) rows.Add(name, typeof(HardwareAddressingReply));
        return rows;
    }

    [Theory, MemberData(nameof(Operations))]
    public void Serialized_members_and_value_checks_match_the_frozen_wire(string name, Type type)
    {
        var arguments = new JsonObject();
        string operation = name;
        if (name is "ManagePlcProtection" or "ManageWatchForceTableWebAccess")
        {
            operation = "ExecuteHardwareSecurity";
            arguments["request"] = new JsonObject { ["Operation"] = name };
        }

        bool Accepts(JsonNode? node)
        {
            try { HardwareFamilyWire.Validate(operation, arguments, node); return true; }
            catch (IOException error)
            {
                Assert.Equal("Malformed hardware worker reply; session stopped: " + operation, error.Message);
                return false;
            }
        }

        CheckSamples(name, type, Accepts);
    }

    [Theory]
    [InlineData(typeof(SecurityResult))]
    [InlineData(typeof(OptionalProductReply))]
    public void Other_step_contracts_match_the_same_step_rule(Type type)
        => CheckSamples("ReadPortalInfo", type, HardwareFamilyWire.TestContract(type));

    private static JsonObject Serialized(object dto) => JsonNode.Parse(WorkerJson.Serialize(FamilyReplyShapes.Populate(dto)))!.AsObject();

    private static void CheckSamples(string operation, Type type, Func<JsonNode?, bool> accepts)
    {
        var reply = Serialized(Activator.CreateInstance(type)!);
        Assert.True(LegacyWire.Accepts(operation, reply));
        Assert.True(accepts(reply));
        foreach (var (name, _) in reply)
        {
            var changed = reply.DeepClone().AsObject();
            foreach (string sample in Samples)
            {
                changed[name] = JsonNode.Parse(sample);
                bool expected = LegacyWire.Accepts(operation, changed);
                Assert.True(accepts(changed) == expected, $"{operation} ({type.Name}.{name} = {sample}) expected acceptance {expected}.");
            }

            changed.Remove(name);
            Assert.False(accepts(changed), $"{operation} ({type.Name}) accepted a reply without {name}.");
            changed.Add("Extra", null);
            Assert.False(accepts(changed), $"{operation} ({type.Name}) accepted Extra in place of {name}.");
        }
        reply.Add("Extra", null);
        Assert.False(accepts(reply));
        Assert.False(accepts(JsonValue.Create(1)));
    }

    private sealed class ExtendedHmiReply
    {
        public object? Value { get; set; }
        public string? Notes { get; set; }
        public PlcSoftwareFailure? Failure { get; set; }
        public bool MayHaveChanged { get; set; }
        public bool OutcomeUnknown { get; set; }
        public bool? MoreResults { get; set; }
    }

    [Fact]
    public void A_new_nullable_member_is_required_even_when_it_serializes_as_null()
    {
        var accepts = HardwareFamilyWire.TestContract(typeof(ExtendedHmiReply));
        var reply = Serialized(new ExtendedHmiReply());
        Assert.True(accepts(reply));
        reply[nameof(ExtendedHmiReply.MoreResults)] = true;
        Assert.True(accepts(reply));
        reply[nameof(ExtendedHmiReply.MoreResults)] = "true";
        Assert.False(accepts(reply));
        reply.Remove(nameof(ExtendedHmiReply.MoreResults));
        Assert.False(accepts(reply));
    }

    [Fact]
    public void An_override_must_name_a_serialized_member()
    {
        var error = Assert.Throws<InvalidOperationException>(() => HardwareFamilyWire.TestContract(typeof(HmiReply), ("Missing", _ => true)));
        Assert.Contains("Missing", error.Message);
    }

    private sealed class UnsupportedCollectionReply
    {
        public IReadOnlyCollection<string> Names { get; } = Array.Empty<string>();
    }

    [Fact]
    public void An_unsupported_collection_is_rejected_when_building_the_contract()
    {
        var error = Assert.Throws<InvalidOperationException>(() => HardwareFamilyWire.TestContract(typeof(UnsupportedCollectionReply)));
        Assert.Contains(typeof(IReadOnlyCollection<string>).ToString(), error.Message);
        Assert.Contains($"{nameof(UnsupportedCollectionReply)}.{nameof(UnsupportedCollectionReply.Names)}", error.Message);
    }

    private sealed class PropertySelectionReply
    {
        public List<HmiReply> Items { get; } = [new HmiReply()];
        [JsonIgnore] public int Ignored => 1;
        public static int Static => 2;
        public int this[int index] => index;
        public int PrivateGetter { private get; set; }
    }

    [Fact]
    public void Only_readable_serialized_properties_participate_in_the_contract()
    {
        var reply = JsonNode.Parse(WorkerJson.Serialize(new PropertySelectionReply()))!.AsObject();
        Assert.Equal(nameof(PropertySelectionReply.Items), Assert.Single(reply).Key);
        var accepts = HardwareFamilyWire.TestContract(typeof(PropertySelectionReply));
        Assert.True(accepts(reply));
        reply[nameof(PropertySelectionReply.Items)] = null;
        Assert.False(accepts(reply));
        reply[nameof(PropertySelectionReply.Items)] = new JsonArray(1);
        Assert.False(accepts(reply));
    }

    // Frozen predicates from HardwareFamilyWire at 6aa4ac44.
    private static class LegacyWire
    {
        private static bool Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out _);
        private static bool Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out _);
        private static bool Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out _);
        private static bool Any(JsonNode? node) => true;
        private static bool Object(JsonNode? node) => node is JsonObject;
        private static bool OptionalText(JsonNode? node) => node == null || Text(node);
        private static bool OptionalNumber(JsonNode? node) => node == null || Number(node);
        private static bool OptionalFlag(JsonNode? node) => node == null || Flag(node);
        private static bool OptionalObject(JsonNode? node) => node == null || node is JsonObject;
        private static bool Texts(JsonNode? node) => node is JsonArray items && items.All(Text);
        private static bool Objects(JsonNode? node) => node is JsonArray items && items.All(Object);

        private static bool Step(JsonNode? reply) => Exactly(reply, ("Message", Text), ("Meta", Object),
            ("OutcomeUnknown", Flag), ("MayHaveChanged", Flag));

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

        internal static bool Accepts(string name, JsonNode? reply) => name switch {
            "ManagePlcProtection" or "ManageWatchForceTableWebAccess" => Step(reply),
            "ExecutePlcB5" => Exactly(reply, ("Blocks", node => node == null || node is JsonArray blocks && blocks.All(B5Block)), ("Count", OptionalNumber),
                ("Events", node => node is JsonArray events && events.All(B5Event)), ("ExportFailures", Texts), ("ImportFailures", Texts),
                    ("ImportedNames", Texts),
                ("Scanned", Number), ("Selected", Number), ("Attempted", Number), ("Succeeded", Number),
                ("Stopped", Flag), ("Ok", Flag), ("Value", Flag), ("Message", Text), ("Meta", OptionalObject),
                ("Data", OptionalObject), ("Failure", SoftwareFailure), ("OutcomeUnknown", Flag),
                ("MayHaveChanged", Flag)),
            "ExecuteVersionControl" or "ExecuteTeamcenter" => Exactly(reply, ("Message", Text),
                ("Items", node => node == null || Texts(node)), ("Meta", Object), ("OutcomeUnknown", Flag),
                ("MayHaveChanged", Flag)),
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
            "ExecuteOnline" => Exactly(reply, ("Value", Any), ("Failure", OptionalObject), ("MayHaveChanged", Flag),
                ("OutcomeUnknown", Flag)),
            "ExecutePlcOrganisation" => Exactly(reply, ("Report", OptionalObject), ("Names", node => node == null || Texts(node)),
                ("TagAddresses", OptionalObject), ("Message", Text), ("Meta", Object), ("Data", OptionalObject),
                ("Created", Texts), ("References", node => node == null || Objects(node)), ("Reason", OptionalText),
                ("Queried", Flag), ("Batch", OptionalObject), ("Compiler", OptionalObject), ("Found", Flag),
                ("Failure", SoftwareFailure),
                ("OutcomeUnknown", Flag), ("MayHaveChanged", Flag)),
            "ExecuteHmi" or "ExecuteUnified" or "ExecuteUnifiedHmi" or "ExecuteUnifiedHmiMetadata" or "ReleaseUnifiedReadCursor" => Exactly(reply,
                ("Value", Any), ("Notes", OptionalText), ("Failure", OptionalObject), ("MayHaveChanged", Flag),
                ("OutcomeUnknown", Flag)),
            "ExecuteLibrary" => Exactly(reply, ("Step", OptionalObject), ("Probe", OptionalObject), ("Import", OptionalObject),
                ("MayHaveChanged", Flag), ("OutcomeUnknown", Flag)),
            "ExecuteOpennessReflection" => Exactly(reply, ("Observation", OptionalObject), ("Failure", OptionalObject), ("MayHaveChanged", Flag),
                ("OutcomeUnknown", Flag)),
            "SeedReferenceHmi" => Exactly(reply, ("Message", OptionalText), ("Imported", node => node == null || Texts(node)),
                ("Failed", node => node == null || node is JsonArray failures && failures
                        .All(f => Exactly(f, ("Path", OptionalText), ("Error", OptionalText)))),
                ("Meta", OptionalObject)),
            _ => false
        };
    }
}

// This part is compiled only by the test project, which links HardwareFamilyWire.cs.
namespace TiaMcp.FoundationHost
{
    internal static partial class HardwareFamilyWire
    {
        internal static Func<JsonNode?, bool> TestContract(Type reply, params (string Name, Func<JsonNode?, bool> Valid)[] overrides)
            => Contract(reply, overrides);
    }
}
