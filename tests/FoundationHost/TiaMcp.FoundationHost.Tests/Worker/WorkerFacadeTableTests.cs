using TiaMcp.Adapters.Contracts;
using TiaMcp.PlcWorker;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// The worker registry table (WorkerOperations.Facades) must keep every wire name the dispatcher served before facades split:
// the root rows partition Names, each family's rows give the pinned FamilyNames array in the same order, and no prefix
// registers one name twice.
public sealed class WorkerFacadeTableTests
{
    private static readonly Dictionary<string, string[]> PinnedFamilyNames = new(StringComparer.Ordinal)
    {
        ["F04"] = new[] { "ExecutePlcSimAdvanced" },
        ["F22"] = new[] { "ExecuteOnline" },
        ["F29"] = new[] { "ExecuteSivarc" },
        ["F31"] = new[] { "ExecuteStartdrive", "ExecuteDcc" },
        ["F30"] = new[] { "ExecuteSafety", "ExecuteSafetyValidation" },
        ["F32"] = new[] { "ExecuteOptionalProduct" },
        ["F34"] = new[] { "ExecuteOptionalProduct" },
        ["F05"] = new[] { "ReadPortalInfo", "ConnectIsolatedPortal", "EnsureOpennessUserGroup", "ReadProjectLifecycleBinding",
            "ArchiveSaveProjectCopy", "ArchiveSavedProject", "RetrieveProjectArchive", "ExecuteMultiuserSession", "ValidateAutomationContext",
            "ExecuteProjectScaffoldPrimitive" },
        ["F07"] = new[] { "ReadProjectProtection", "ExecuteProjectUsers", "ExecuteCertificate", "ExecuteSecurityDeep", "ExecuteDeviceUsers",
            "ExecuteHardwareSecurity" },
        ["F33"] = new[] { "ExecuteVersionControl", "ExecuteTeamcenter" },
        ["F26"] = new[] { "ExecuteUnifiedHmi", "ExecuteUnifiedHmiMetadata" },
        ["F27"] = new[] { "ExecuteUnified" },
        ["F28"] = new[] { "ExecuteUnified", "ReleaseUnifiedReadCursor" },
        ["F24"] = new[] { "ExecuteHmi" },
        ["F25"] = new[] { "ExecuteHmi" },
        ["F10"] = new[] { "ExecutePlcB5" },
        ["F14"] = new[] { "ExecutePlcB5" },
        ["F15"] = new[] { "ExecutePlcB5" },
        ["F23"] = new[] { "ExecuteLibrary" },
        ["F06"] = new[] { "ExecuteEngineeringServices", "BeginEngineeringTransaction", "ReadEngineeringTransaction", "CommitEngineeringTransaction",
            "DisposeEngineeringTransaction" },
        ["F35"] = new[] { "ExecuteOpennessReflection" },
        ["F08"] = new[] { "ExecutePlcOrganisation" },
        ["F09"] = new[] { "ExecutePlcOrganisation", "SeedReferenceHmi" },
        ["F11"] = new[] { "ExecutePlcOrganisation" },
        ["F12"] = new[] { "ExecutePlcOrganisation" },
        ["F13"] = new[] { "ExecutePlcOrganisation" },
        ["F16"] = new[] { "ExecutePlcOrganisation" },
        ["F17"] = new[] { "ExecutePlcOrganisation" },
        ["F19"] = new[] { "ReadHardwareIoAddresses", "DescribeHardwareIoChildren", "SetHardwareIoAddress", "ReadHardwareAddressing",
            "UpdateHardwareAddress", "ReadHardwareIpAddress" },
        ["F18"] = new[] { "HardwareCreateDevice", "HardwareCreateCatalogDevice", "HardwareCreateGsdDevice", "HardwareCreateDeviceFallback",
            "HardwareLegacySearchInstalledGsdDevices", "HardwareLegacySearchHardwareCatalog", "HardwareDescribeDevices", "HardwareDescribeDeviceAt",
            "HardwareDescribeItemAt", "HardwareReadItemTree", "HardwareReadPlcNames", "HardwareLegacySetDeviceItemAttribute",
            "HardwareLegacySetCpuCommonSettings", "HardwareLegacyDumpDeviceAttributes", "HardwareReadPlugLocations", "HardwarePlugModule",
            "HardwareManageHardwareObject", "HardwareReadCommunicationConnections", "HardwareManageCommunicationConnection",
            "HardwareExchangeSystemDiagnosticsSettings", "HardwareReadHardwareFeatures", "HardwareManageDeviceServiceObjects",
            "HardwareManageHardwareUtilities", "HardwareManageDeviceUserGroup" },
        ["F20"] = new[] { "HardwareReadIoSystems", "HardwareManageIoSystem", "HardwareReadNetworkDomains", "HardwareManageNetworkDomain",
            "HardwareReadTransferAreas", "HardwareManageTransferArea", "HardwareReadDeviceItemChannels", "HardwareUpdateDeviceItemChannel",
            "HardwareManagePortInterconnection", "HardwareGetProjectTopology", "HardwareEnsureSubnet", "HardwareAttachDeviceNodeToSubnet",
            "ReadHardwareOwnerCandidates", "ReadHardwareWhitelistedServices", "HardwareGetDeviceItemNetworkInfo",
            "HardwareProbeConnectDeviceNodesToSubnet", "HardwareReadCommunicationConnections", "HardwareManageCommunicationConnection" },
        ["F21"] = new[] { "ExportHardwareAml", "ImportHardwareAml" },
    };

    // The dispatcher's direct modules before the registry: plc-paging, plc-analysis and the two diagnostics modules.
    private static readonly string[] PinnedDirectOperations = {
        "plc-paging.ReadBlockPage", "plc-analysis.ExportBlockDocument", "diagnostics.ReadProbePortalInfo", "diagnostics.ReadProbeSivarc",
        "diagnostics.ExecuteProbeMasterCopy", "diagnostics.ExportProbeAlarmTextLists", "diagnostics.ReadProbeProjectTexts"
    };

    // The root operations (WorkerOperations.Names) before the registry, in their original order.
    private static readonly string[] PinnedRootNames = {
        "SearchHardwareCatalog", "ReadState", "ReadPortalProcessProjects", "ReadPortalConnectReadiness", "ReadWatchTableNames",
        "ReadTechnologyObjects", "PlanPlcExternalSourceImport", "DeletePlcExternalSource", "AddDeviceWithFallback", "ImportPlcExternalSource",
        "GenerateBlocksFromExternalSource", "ReadSoftwareInfo", "ReadSoftwareTree", "ReadBlockInfo", "ReadTypeInfo", "ReadExternalSourceNames",
        "Attach", "Disconnect", "ListProjects", "BindProject", "OpenProject", "CreateProject", "SaveProject", "CloseProject",
        // ISSUE-29: the host-internal release after a project-closed refusal (no MCP tool).
        "ReleaseClosedProject", "ReadProjectTree",
        "ReadBlocks", "ReadBlockHierarchy", "ReadTypes", "ReadTagTableNames", "ListTags", "ListUserConstants", "ListSystemConstants",
        "ImportFromDocuments", "ImportBlocksFromDocuments", "ImportBlocksFromDirectory", "ImportPlcProgramFromDirectory", "ExportAsDocuments",
        "ExportBlocksAsDocuments", "ExportPlcWatchTable", "ExportTechnologyObject", "ExportBlocks", "ExportTypes", "ExportTagTables",
        "ExportBlock", "ExportType", "ExportTagTable", "ImportBlocks", "ImportTypes", "ImportTagTables", "CreateTagTable", "CreateTag",
        "CreateUserConstant", "CompileSoftware"
    };

    public static IEnumerable<object[]> Families() => ReleaseToolFamilies.All.Select(family => new object[] { family.Name });

    [Theory, MemberData(nameof(Families))]
    public void Family_rows_give_the_pinned_names_in_order_under_the_family_prefix(string name)
    {
        var family = ReleaseToolFamilies.All.Single(f => f.Name == name);
        Assert.Equal(PinnedFamilyNames.TryGetValue(name, out var pinned) ? pinned : Array.Empty<string>(), WorkerOperations.FamilyNames(name));
        var rows = WorkerOperations.Facades.Where(row => row.Family == name).ToArray();
        Assert.All(rows, row => Assert.Equal(family.OperationPrefix, row.Prefix));
        Assert.Equal(rows.Sum(row => row.Names.Length), rows.SelectMany(row => row.Names).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_pinned_family_is_a_ported_family()
        => Assert.All(PinnedFamilyNames.Keys, name => Assert.Contains(ReleaseToolFamilies.All, family => family.Name == name));

    [Fact]
    public void Root_rows_partition_Names()
    {
        var root = WorkerOperations.Facades.Where(row => row.Prefix.Length == 0).SelectMany(row => row.Names).ToArray();
        Assert.Equal(root.Length, root.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(WorkerOperations.Names.OrderBy(name => name, StringComparer.Ordinal), root.OrderBy(name => name, StringComparer.Ordinal));
        Assert.All(WorkerOperations.Facades.Where(row => row.Prefix.Length == 0), row => Assert.Equal("", row.Family));
        // Names is derived from the root rows; both must keep the pinned root operations in their original order.
        Assert.Equal(PinnedRootNames, root);
        Assert.Equal(PinnedRootNames, WorkerOperations.Names.ToArray());
    }

    [Fact]
    public void Rows_outside_root_and_families_are_the_pinned_direct_operations()
    {
        var direct = WorkerOperations.Facades
            .Where(row => row.Prefix.Length != 0 && ReleaseToolFamilies.All.All(family => family.Name != row.Family))
            .SelectMany(row => row.Names.Select(name => row.Prefix + "." + name)).ToArray();
        Assert.Equal(PinnedDirectOperations, direct);
        Assert.All(WorkerOperations.Facades.Where(row => row.Prefix.Length != 0 && ReleaseToolFamilies.All.All(family => family.Name != row.Family)),
            row => Assert.Equal(row.Prefix, row.Family));
    }

    [Fact]
    public void No_prefix_registers_a_name_twice_and_every_row_has_a_facade_type()
    {
        var keys = WorkerOperations.Facades.SelectMany(row => row.Names.Select(name => row.Prefix + "." + name)).ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(WorkerOperations.Facades, row =>
        {
            Assert.NotEmpty(row.Names);
            Assert.Matches("^[A-Za-z][A-Za-z0-9]*(\\.[A-Za-z][A-Za-z0-9]*)+$", row.Facade);
        });
    }

    [Fact]
    public void FacadeOf_resolves_shared_names_by_prefix()
    {
        Assert.Equal("TiaMcp.Adapters.OnlineOperations", WorkerOperations.FacadeOf("plc-online", "ExecuteOnline"));
        Assert.Equal("TiaMcp.PlcWorker.ProjectTextProbeWorker", WorkerOperations.FacadeOf("diagnostics", "ReadProbeProjectTexts"));
        Assert.Equal("TiaMcp.PlcWorker.Runtime.PlcSimAdvancedAdapter", WorkerOperations.FacadeOf("runtime-channels", "ExecutePlcSimAdvanced"));
        Assert.Equal(WorkerOperations.FacadeOf("hardware-devices", "HardwareReadCommunicationConnections"),
            WorkerOperations.FacadeOf("hardware-network", "HardwareReadCommunicationConnections"));
        Assert.Throws<InvalidOperationException>(() => WorkerOperations.FacadeOf("", "ExecuteOnline"));
    }

    // ARCH-4 (recipe R7b): each 4B-4D step adds the rows it moved out of the foundation engine.
    [Theory]
    [InlineData("version-control", "ExecuteVersionControl", "TiaMcp.Adapters.VersionControlOperations")]
    [InlineData("version-control", "ExecuteTeamcenter", "TiaMcp.Adapters.VersionControlOperations")]
    [InlineData("plc-safety", "ExecuteSafety", "TiaMcp.Adapters.SafetyOperations")]
    [InlineData("plc-safety", "ExecuteSafetyValidation", "TiaMcp.Adapters.SafetyOperations")]
    [InlineData("plc-online", "ExecuteOnline", "TiaMcp.Adapters.OnlineOperations")]
    [InlineData("cfc-charts", "ExecuteOptionalProduct", "TiaMcp.Adapters.OptionalProductOperations")]
    [InlineData("optional-products", "ExecuteOptionalProduct", "TiaMcp.Adapters.OptionalProductOperations")]
    [InlineData("engineering-services", "ExecuteEngineeringServices", "TiaMcp.Adapters.EngineeringServicesOperations")]
    [InlineData("engineering-services", "BeginEngineeringTransaction", "TiaMcp.Adapters.EngineeringServicesOperations")]
    [InlineData("engineering-services", "ReadEngineeringTransaction", "TiaMcp.Adapters.EngineeringServicesOperations")]
    [InlineData("engineering-services", "CommitEngineeringTransaction", "TiaMcp.Adapters.EngineeringServicesOperations")]
    [InlineData("engineering-services", "DisposeEngineeringTransaction", "TiaMcp.Adapters.EngineeringServicesOperations")]
    [InlineData("openness-reflection", "ExecuteOpennessReflection", "TiaMcp.Adapters.EngineeringServicesOperations")]
    [InlineData("libraries", "ExecuteLibrary", "TiaMcp.Adapters.LibraryOperations")]
    [InlineData("hmi-unified", "ExecuteUnifiedHmi", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("hmi-unified", "ExecuteUnifiedHmiMetadata", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("hmi-unified-model", "ExecuteUnified", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("hmi-unified-exchange", "ExecuteUnified", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("hmi-unified-exchange", "ReleaseUnifiedReadCursor", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("hmi-generic", "ExecuteHmi", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("hmi-classic", "ExecuteHmi", "TiaMcp.Adapters.HmiOperations")]
    [InlineData("sivarc", "ExecuteSivarc", "TiaMcp.Adapters.OptionalEngineeringOperations")]
    [InlineData("startdrive", "ExecuteStartdrive", "TiaMcp.Adapters.OptionalEngineeringOperations")]
    [InlineData("startdrive", "ExecuteDcc", "TiaMcp.Adapters.OptionalEngineeringOperations")]
    [InlineData("project-security", "ReadProjectProtection", "TiaMcp.Adapters.ProjectSecurityOperations")]
    [InlineData("project-security", "ExecuteProjectUsers", "TiaMcp.Adapters.ProjectSecurityOperations")]
    [InlineData("project-security", "ExecuteCertificate", "TiaMcp.Adapters.ProjectSecurityOperations")]
    [InlineData("project-security", "ExecuteSecurityDeep", "TiaMcp.Adapters.ProjectSecurityOperations")]
    [InlineData("project-security", "ExecuteDeviceUsers", "TiaMcp.Adapters.ProjectSecurityOperations")]
    [InlineData("project-security", "ExecuteHardwareSecurity", "TiaMcp.Adapters.ProjectSecurityOperations")]
    [InlineData("project-lifecycle", "ReadPortalInfo", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ConnectIsolatedPortal", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "EnsureOpennessUserGroup", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ReadProjectLifecycleBinding", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ArchiveSaveProjectCopy", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ArchiveSavedProject", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "RetrieveProjectArchive", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ExecuteMultiuserSession", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ValidateAutomationContext", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    [InlineData("project-lifecycle", "ExecuteProjectScaffoldPrimitive", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    // ARCH-4C-5: the diagnostics row splits; the portal probe lives in the lifecycle facade's ProjectPortalInfo.cs.
    [InlineData("diagnostics", "ReadProbePortalInfo", "TiaMcp.Adapters.ProjectLifecycleOperations")]
    // ARCH-4C-1: the project-text probe stays a worker facade; its constructor now takes the engineering-services facade.
    [InlineData("diagnostics", "ReadProbeProjectTexts", "TiaMcp.PlcWorker.ProjectTextProbeWorker")]
    // ARCH-4D-1: the root PLC reads (the root rows split by class in name order) and block paging.
    [InlineData("", "ReadWatchTableNames", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadTechnologyObjects", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadSoftwareInfo", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadSoftwareTree", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadBlockInfo", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadTypeInfo", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadExternalSourceNames", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadProjectTree", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadBlocks", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadBlockHierarchy", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadTypes", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ReadTagTableNames", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ListTags", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ListUserConstants", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("", "ListSystemConstants", "TiaMcp.Adapters.PlcReadOperations")]
    [InlineData("plc-paging", "ReadBlockPage", "TiaMcp.Adapters.PlcReadOperations")]
    // ARCH-4D-2: the root PLC exports, imports and creates and the block-document export.
    [InlineData("", "PlanPlcExternalSourceImport", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "DeletePlcExternalSource", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportPlcExternalSource", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "GenerateBlocksFromExternalSource", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportFromDocuments", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportBlocksFromDocuments", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportBlocksFromDirectory", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportPlcProgramFromDirectory", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportAsDocuments", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportBlocksAsDocuments", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportPlcWatchTable", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportTechnologyObject", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportBlocks", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportTypes", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportTagTables", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportBlock", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportType", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ExportTagTable", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportBlocks", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportTypes", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "ImportTagTables", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "CreateTagTable", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "CreateTag", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("", "CreateUserConstant", "TiaMcp.Adapters.PlcExchangeOperations")]
    [InlineData("plc-analysis", "ExportBlockDocument", "TiaMcp.Adapters.PlcExchangeOperations")]
    // ARCH-4D-3: PLC organisation (F08, F09, F11-F13, F16, F17), the B5 families (F10, F14, F15) and the root compile.
    [InlineData("plc-organisation", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-software", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-software", "SeedReferenceHmi", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-sources", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-watch", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-technology", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-integrity", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-compile", "ExecutePlcOrganisation", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-documents", "ExecutePlcB5", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-alarms", "ExecutePlcB5", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("plc-opcua", "ExecutePlcB5", "TiaMcp.Adapters.PlcOrganisationOperations")]
    [InlineData("", "CompileSoftware", "TiaMcp.Adapters.PlcOrganisationOperations")]
    // ARCH-4D-4: hardware-network (F20) and the F18 user-group row. The rows follow the class that declares each method: the subnet
    // methods (HardwareLegacyWrites.cs) bind the hardware device facade since ARCH-4D-5a, and the communication-connection methods
    // shared with F18 (HardwareServices.cs) since ARCH-4D-5b.
    [InlineData("hardware-network", "HardwareReadIoSystems", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareManageIoSystem", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareReadNetworkDomains", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareManageNetworkDomain", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareReadTransferAreas", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareManageTransferArea", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareReadDeviceItemChannels", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareUpdateDeviceItemChannel", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareManagePortInterconnection", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareGetProjectTopology", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareEnsureSubnet", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-network", "HardwareAttachDeviceNodeToSubnet", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-network", "ReadHardwareOwnerCandidates", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "ReadHardwareWhitelistedServices", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareGetDeviceItemNetworkInfo", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareProbeConnectDeviceNodesToSubnet", "TiaMcp.Adapters.HardwareNetworkOperations")]
    [InlineData("hardware-network", "HardwareReadCommunicationConnections", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-network", "HardwareManageCommunicationConnection", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareManageDeviceUserGroup", "TiaMcp.Adapters.HardwareNetworkOperations")]
    // ARCH-4D-5a: the hardware device facade binds the first 16 hardware-devices (F18) names, the two F20 subnet rows above (whose
    // methods live in HardwareLegacyWrites.cs) and the root catalog search and device creation; ARCH-4D-5b adds the F18 service rows.
    [InlineData("hardware-devices", "HardwareCreateDevice", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareCreateCatalogDevice", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareCreateGsdDevice", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareCreateDeviceFallback", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareLegacySearchInstalledGsdDevices", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareLegacySearchHardwareCatalog", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareDescribeDevices", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareDescribeDeviceAt", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareDescribeItemAt", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareReadItemTree", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareReadPlcNames", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareLegacySetDeviceItemAttribute", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareLegacySetCpuCommonSettings", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareLegacyDumpDeviceAttributes", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareReadPlugLocations", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwarePlugModule", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("", "SearchHardwareCatalog", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("", "AddDeviceWithFallback", "TiaMcp.Adapters.HardwareDeviceOperations")]
    // ARCH-4D-5b: the F18 service rows (HardwareServices.cs; the two communication-connection rows of F20 above share their methods),
    // hardware-addressing (F19) and hardware-aml (F21).
    [InlineData("hardware-devices", "HardwareManageHardwareObject", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareReadCommunicationConnections", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareManageCommunicationConnection", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareExchangeSystemDiagnosticsSettings", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareReadHardwareFeatures", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareManageDeviceServiceObjects", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-devices", "HardwareManageHardwareUtilities", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-addressing", "ReadHardwareIoAddresses", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-addressing", "DescribeHardwareIoChildren", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-addressing", "SetHardwareIoAddress", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-addressing", "ReadHardwareAddressing", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-addressing", "UpdateHardwareAddress", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-addressing", "ReadHardwareIpAddress", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-aml", "ExportHardwareAml", "TiaMcp.Adapters.HardwareDeviceOperations")]
    [InlineData("hardware-aml", "ImportHardwareAml", "TiaMcp.Adapters.HardwareDeviceOperations")]
    public void Moved_rows_name_their_domain_facade(string prefix, string name, string facade)
        => Assert.Equal(facade, WorkerOperations.FacadeOf(prefix, name));

    // ARCH-4D-5b: after the domain moves only the root session rows and the three engine crash probes (diagnostics) still name the
    // foundation engine; every other row names a domain facade class.
    [Fact]
    public void Only_root_session_rows_and_engine_probes_name_the_foundation_engine()
    {
        var engine = WorkerOperations.Facades.Where(row => row.Facade == "TiaMcp.Adapters.AdapterRoot")
            .SelectMany(row => row.Names.Select(name => row.Prefix + "." + name)).ToArray();
        Assert.Equal(new[] {
            ".ReadState", ".ReadPortalProcessProjects", ".ReadPortalConnectReadiness", ".Attach", ".Disconnect", ".ListProjects", ".BindProject",
            ".OpenProject", ".CreateProject", ".SaveProject", ".CloseProject", ".ReleaseClosedProject", "diagnostics.ReadProbeSivarc",
            "diagnostics.ExecuteProbeMasterCopy",
            "diagnostics.ExportProbeAlarmTextLists" }, engine);
        Assert.All(WorkerOperations.Facades.Where(row => row.Prefix.Length != 0 && row.Prefix != "diagnostics"), row =>
            Assert.NotEqual("TiaMcp.Adapters.AdapterRoot", row.Facade));
    }

    public static IEnumerable<object[]> Releases() => TiaMcp.Versioning.TiaVersionCatalog.Runnable.Select(release => new object[] { release.Key });

    [Theory, MemberData(nameof(Releases))]
    public void A_release_dispatches_every_non_family_row_and_only_its_available_families(string release)
    {
        var rows = WorkerOperations.FacadesFor(release).ToArray();
        Assert.All(WorkerOperations.Facades.Where(row => ReleaseToolFamilies.All.All(family => family.Name != row.Family)), row => Assert.Contains(row, rows));
        Assert.All(ReleaseToolFamilies.All, family => Assert.Equal(family.Available(release) && WorkerOperations.FamilyNames(family.Name).Length != 0,
            rows.Any(row => row.Family == family.Name)));
    }
}
