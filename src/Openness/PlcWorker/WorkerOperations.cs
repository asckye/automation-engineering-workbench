using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.PlcWorker
{
    internal static class WorkerOperations
    {
        internal static bool IsIndependentRuntime(string operation) => operation == "runtime-channels.ExecutePlcSimAdvanced";
        internal static bool IsSimulatorRead(JsonObject? request) => request?["operation"] is JsonValue value && value.TryGetValue<string>(out var operation)
            && operation is "ReadPlcSimAdvancedTags" or "ReadPlcSimAdvancedInstances";
        internal static bool IsSimulatorRead(string name, JsonObject? arguments) =>
            IsIndependentRuntime(name) && IsSimulatorRead(arguments?["request"] as JsonObject);
        internal static bool IsReadOnly(string name, JsonObject? arguments) =>
            IsSimulatorRead(name, arguments) || IsReadOnly(name);
        internal static string[] FamilyTools(TiaMcp.Adapters.Contracts.ReleaseToolFamilies.Family family)
            => TiaMcp.Adapters.Contracts.ReleaseToolFamilies.WorkerTools(family);
        // One row binds operation names under one wire prefix ("" for the root) to one compiled facade type. Several rows may share a
        // prefix or a family; FamilyNames(family) is the concatenation of that family's rows in table order. Type names are strings
        // because the host links this file without the worker or adapter assemblies.
        internal sealed class WorkerFacade
        {
            internal WorkerFacade(string prefix, string family, string facade, params string[] names)
            { Prefix = prefix; Family = family; Facade = facade; Names = names; }
            internal string Prefix { get; }
            internal string Family { get; }
            internal string Facade { get; }
            internal string[] Names { get; }
        }
        private static readonly string Engine = "TiaMcp.Adapters.AdapterRoot";
        internal static readonly WorkerFacade[] Facades = {
            // ARCH-4D-1, 4D-2, 4D-3 and 4D-5a: the root rows split into consecutive rows per class, so the root names keep their order.
            new WorkerFacade("", "", "TiaMcp.Adapters.HardwareDeviceOperations", "SearchHardwareCatalog"),
            new WorkerFacade("", "", Engine, "ReadState", "ReadPortalProcessProjects", "ReadPortalConnectReadiness"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcReadOperations", "ReadWatchTableNames", "ReadTechnologyObjects"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcExchangeOperations", "PlanPlcExternalSourceImport", "DeletePlcExternalSource"),
            new WorkerFacade("", "", "TiaMcp.Adapters.HardwareDeviceOperations", "AddDeviceWithFallback"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcExchangeOperations", "ImportPlcExternalSource", "GenerateBlocksFromExternalSource"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcReadOperations", "ReadSoftwareInfo", "ReadSoftwareTree", "ReadBlockInfo", "ReadTypeInfo",
                "ReadExternalSourceNames"),
            // ISSUE-29: ReleaseClosedProject is host-internal (not an MCP tool); the host sends it after a project-closed refusal.
            new WorkerFacade("", "", Engine, "Attach", "Disconnect", "ListProjects", "BindProject", "OpenProject", "CreateProject", "SaveProject",
                "CloseProject", "ReleaseClosedProject"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcReadOperations", "ReadProjectTree", "ReadBlocks", "ReadBlockHierarchy", "ReadTypes",
                "ReadTagTableNames", "ListTags", "ListUserConstants", "ListSystemConstants"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcExchangeOperations",
                "ImportFromDocuments", "ImportBlocksFromDocuments", "ImportBlocksFromDirectory", "ImportPlcProgramFromDirectory", "ExportAsDocuments",
                "ExportBlocksAsDocuments", "ExportPlcWatchTable", "ExportTechnologyObject", "ExportBlocks", "ExportTypes", "ExportTagTables",
                "ExportBlock", "ExportType", "ExportTagTable", "ImportBlocks", "ImportTypes", "ImportTagTables", "CreateTagTable", "CreateTag",
                "CreateUserConstant"),
            new WorkerFacade("", "", "TiaMcp.Adapters.PlcOrganisationOperations", "CompileSoftware"),
            new WorkerFacade("plc-paging", "plc-paging", "TiaMcp.Adapters.PlcReadOperations", "ReadBlockPage"),
            new WorkerFacade("plc-analysis", "plc-analysis", "TiaMcp.Adapters.PlcExchangeOperations", "ExportBlockDocument"),
            new WorkerFacade("diagnostics", "diagnostics", "TiaMcp.Adapters.ProjectLifecycleOperations", "ReadProbePortalInfo"),
            new WorkerFacade("diagnostics", "diagnostics", Engine, "ReadProbeSivarc", "ExecuteProbeMasterCopy", "ExportProbeAlarmTextLists"),
            new WorkerFacade("diagnostics", "diagnostics", "TiaMcp.PlcWorker.ProjectTextProbeWorker", "ReadProbeProjectTexts"),
            new WorkerFacade("runtime-channels", "F04", "TiaMcp.PlcWorker.Runtime.PlcSimAdvancedAdapter", "ExecutePlcSimAdvanced"),
            new WorkerFacade("plc-online", "F22", "TiaMcp.Adapters.OnlineOperations", "ExecuteOnline"),
            new WorkerFacade("sivarc", "F29", "TiaMcp.Adapters.OptionalEngineeringOperations", "ExecuteSivarc"),
            new WorkerFacade("startdrive", "F31", "TiaMcp.Adapters.OptionalEngineeringOperations", "ExecuteStartdrive"),
            new WorkerFacade("startdrive", "F31", "TiaMcp.Adapters.OptionalEngineeringOperations", "ExecuteDcc"),
            new WorkerFacade("plc-safety", "F30", "TiaMcp.Adapters.SafetyOperations", "ExecuteSafety"),
            new WorkerFacade("plc-safety", "F30", "TiaMcp.Adapters.SafetyOperations", "ExecuteSafetyValidation"),
            new WorkerFacade("cfc-charts", "F32", "TiaMcp.Adapters.OptionalProductOperations", "ExecuteOptionalProduct"),
            new WorkerFacade("optional-products", "F34", "TiaMcp.Adapters.OptionalProductOperations", "ExecuteOptionalProduct"),
            new WorkerFacade("project-lifecycle", "F05", "TiaMcp.Adapters.ProjectLifecycleOperations",
                "ReadPortalInfo", "ConnectIsolatedPortal", "EnsureOpennessUserGroup", "ReadProjectLifecycleBinding", "ArchiveSaveProjectCopy",
                "ArchiveSavedProject", "RetrieveProjectArchive", "ExecuteMultiuserSession", "ValidateAutomationContext", "ExecuteProjectScaffoldPrimitive"),
            new WorkerFacade("project-security", "F07", "TiaMcp.Adapters.ProjectSecurityOperations",
                "ReadProjectProtection", "ExecuteProjectUsers", "ExecuteCertificate", "ExecuteSecurityDeep", "ExecuteDeviceUsers", "ExecuteHardwareSecurity"),
            new WorkerFacade("version-control", "F33", "TiaMcp.Adapters.VersionControlOperations", "ExecuteVersionControl"),
            new WorkerFacade("version-control", "F33", "TiaMcp.Adapters.VersionControlOperations", "ExecuteTeamcenter"),
            new WorkerFacade("hmi-unified", "F26", "TiaMcp.Adapters.HmiOperations", "ExecuteUnifiedHmi", "ExecuteUnifiedHmiMetadata"),
            new WorkerFacade("hmi-unified-model", "F27", "TiaMcp.Adapters.HmiOperations", "ExecuteUnified"),
            new WorkerFacade("hmi-unified-exchange", "F28", "TiaMcp.Adapters.HmiOperations", "ExecuteUnified", "ReleaseUnifiedReadCursor"),
            new WorkerFacade("hmi-generic", "F24", "TiaMcp.Adapters.HmiOperations", "ExecuteHmi"),
            new WorkerFacade("hmi-classic", "F25", "TiaMcp.Adapters.HmiOperations", "ExecuteHmi"),
            new WorkerFacade("plc-documents", "F10", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcB5"),
            new WorkerFacade("plc-alarms", "F14", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcB5"),
            new WorkerFacade("plc-opcua", "F15", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcB5"),
            new WorkerFacade("libraries", "F23", "TiaMcp.Adapters.LibraryOperations", "ExecuteLibrary"),
            new WorkerFacade("engineering-services", "F06", "TiaMcp.Adapters.EngineeringServicesOperations",
                "ExecuteEngineeringServices", "BeginEngineeringTransaction", "ReadEngineeringTransaction", "CommitEngineeringTransaction",
                "DisposeEngineeringTransaction"),
            new WorkerFacade("openness-reflection", "F35", "TiaMcp.Adapters.EngineeringServicesOperations", "ExecuteOpennessReflection"),
            new WorkerFacade("plc-organisation", "F08", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation"),
            new WorkerFacade("plc-software", "F09", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation", "SeedReferenceHmi"),
            new WorkerFacade("plc-sources", "F11", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation"),
            new WorkerFacade("plc-watch", "F12", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation"),
            new WorkerFacade("plc-technology", "F13", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation"),
            new WorkerFacade("plc-integrity", "F16", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation"),
            new WorkerFacade("plc-compile", "F17", "TiaMcp.Adapters.PlcOrganisationOperations", "ExecutePlcOrganisation"),
            new WorkerFacade("hardware-addressing", "F19", "TiaMcp.Adapters.HardwareDeviceOperations",
                "ReadHardwareIoAddresses", "DescribeHardwareIoChildren", "SetHardwareIoAddress", "ReadHardwareAddressing", "UpdateHardwareAddress",
                "ReadHardwareIpAddress"),
            // ARCH-4D-4, 4D-5a and 4D-5b: the F18 and F20 rows split into consecutive rows by the class that declares each method, so
            // FamilyNames keeps its order.
            new WorkerFacade("hardware-devices", "F18", "TiaMcp.Adapters.HardwareDeviceOperations",
                "HardwareCreateDevice", "HardwareCreateCatalogDevice", "HardwareCreateGsdDevice", "HardwareCreateDeviceFallback",
                "HardwareLegacySearchInstalledGsdDevices", "HardwareLegacySearchHardwareCatalog", "HardwareDescribeDevices", "HardwareDescribeDeviceAt",
                "HardwareDescribeItemAt", "HardwareReadItemTree", "HardwareReadPlcNames", "HardwareLegacySetDeviceItemAttribute",
                "HardwareLegacySetCpuCommonSettings", "HardwareLegacyDumpDeviceAttributes", "HardwareReadPlugLocations", "HardwarePlugModule",
                "HardwareManageHardwareObject", "HardwareReadCommunicationConnections", "HardwareManageCommunicationConnection",
                "HardwareExchangeSystemDiagnosticsSettings", "HardwareReadHardwareFeatures", "HardwareManageDeviceServiceObjects",
                "HardwareManageHardwareUtilities"),
            new WorkerFacade("hardware-devices", "F18", "TiaMcp.Adapters.HardwareNetworkOperations", "HardwareManageDeviceUserGroup"),
            new WorkerFacade("hardware-network", "F20", "TiaMcp.Adapters.HardwareNetworkOperations",
                "HardwareReadIoSystems", "HardwareManageIoSystem", "HardwareReadNetworkDomains", "HardwareManageNetworkDomain", "HardwareReadTransferAreas",
                "HardwareManageTransferArea", "HardwareReadDeviceItemChannels", "HardwareUpdateDeviceItemChannel", "HardwareManagePortInterconnection",
                "HardwareGetProjectTopology"),
            new WorkerFacade("hardware-network", "F20", "TiaMcp.Adapters.HardwareDeviceOperations", "HardwareEnsureSubnet",
                "HardwareAttachDeviceNodeToSubnet"),
            new WorkerFacade("hardware-network", "F20", "TiaMcp.Adapters.HardwareNetworkOperations", "ReadHardwareOwnerCandidates",
                "ReadHardwareWhitelistedServices", "HardwareGetDeviceItemNetworkInfo", "HardwareProbeConnectDeviceNodesToSubnet"),
            new WorkerFacade("hardware-network", "F20", "TiaMcp.Adapters.HardwareDeviceOperations", "HardwareReadCommunicationConnections",
                "HardwareManageCommunicationConnection"),
            new WorkerFacade("hardware-aml", "F21", "TiaMcp.Adapters.HardwareDeviceOperations", "ExportHardwareAml", "ImportHardwareAml")
        };
        // The rows a release dispatches: every non-family row, and the rows of the ported families available in that release.
        internal static IEnumerable<WorkerFacade> FacadesFor(string release) => Facades.Where(row =>
            TiaMcp.Adapters.Contracts.ReleaseToolFamilies.All.FirstOrDefault(family => family.Name == row.Family) is not { } family
            || family.Available(release));
        internal static string[] FamilyNames(string family) => Facades.Where(row => row.Family == family).SelectMany(row => row.Names).ToArray();
        // The compiled facade type that serves one operation name under one prefix.
        internal static string FacadeOf(string prefix, string name)
            => Facades.Single(row => row.Prefix == prefix && Array.IndexOf(row.Names, name) >= 0).Facade;
        // Reviewed operations whose "<name>Scoped" overload binds the extended scope arguments under the legacy wire name.
        internal static readonly HashSet<string> ScopedOperations = new HashSet<string>(StringComparer.Ordinal) {
            "ListTags", "ListUserConstants", "ListSystemConstants", "ExportBlock", "ExportType", "ExportTagTable",
            "ImportBlocks", "ImportTypes", "ImportTagTables", "CompileSoftware", "Attach"
        };
        internal static bool IsFamilyOperation(string name)
        {
            foreach (var family in TiaMcp.Adapters.Contracts.ReleaseToolFamilies.All)
                foreach (var operation in FamilyNames(family.Name))
                    if (name == family.OperationPrefix + "." + operation) return true;
            return false;
        }
        // Not a const: string constants in this class are operation names (pinned-timeout coverage reads them).
        internal static readonly string CrashProbeVariable = "TIA_MCP_CRASH_PROBES";
        // Hidden crash probes answer "disabled" before argument, confirmation or project identity checks touch the native session.
        internal static string? DisabledProbeReply(string name, string? enabled)
            => name.StartsWith("diagnostics.", StringComparison.Ordinal) && enabled != "1" ? "{\"status\":\"disabled\",\"steps\":[]}" : null;
        internal static Action<string> MutationIdentity(string name, Action<string> nativeIdentity, Action<string>? sharedFamilyIdentity)
            => sharedFamilyIdentity != null && IsFamilyOperation(name) ? sharedFamilyIdentity : nativeIdentity;
        private static bool IsFamilyRead(string name) => name == "project-security.ReadProjectProtection"
            || name == "hardware-addressing.ReadHardwareIoAddresses"
            || name == "hardware-addressing.DescribeHardwareIoChildren" || name == "hardware-addressing.ReadHardwareAddressing"
            || name == "hardware-addressing.ReadHardwareIpAddress" || name == "hardware-aml.ExportHardwareAml"
            || new[] {
                "hardware-devices.HardwareLegacySearchInstalledGsdDevices", "hardware-devices.HardwareLegacySearchHardwareCatalog",
                    "hardware-devices.HardwareDescribeDevices", "hardware-devices.HardwareDescribeDeviceAt", "hardware-devices.HardwareDescribeItemAt",
                    "hardware-devices.HardwareReadItemTree", "hardware-devices.HardwareReadPlcNames", "hardware-devices.HardwareLegacyDumpDeviceAttributes",
                    "hardware-devices.HardwareReadPlugLocations", "hardware-devices.HardwareReadHardwareFeatures", "hardware-network.HardwareReadIoSystems",
                    "hardware-network.HardwareReadNetworkDomains", "hardware-network.HardwareReadTransferAreas",
                    "hardware-network.HardwareReadDeviceItemChannels", "hardware-network.HardwareGetProjectTopology",
                    "hardware-network.ReadHardwareOwnerCandidates", "hardware-network.ReadHardwareWhitelistedServices",
                    "hardware-network.HardwareGetDeviceItemNetworkInfo", "hardware-network.HardwareReadCommunicationConnections"
            }.Contains(name, StringComparer.Ordinal);
        internal static bool RequiresPortal(string name) => name != "hmi-unified.ExecuteUnifiedHmiMetadata"
            && !name.StartsWith("diagnostics.", StringComparison.Ordinal)
            && name != "hmi-unified-exchange.ReleaseUnifiedReadCursor" && name != "runtime-channels.ExecutePlcSimAdvanced"
            && name != "project-lifecycle.ReadPortalInfo" && name != "project-lifecycle.ValidateAutomationContext"
            && name != "project-lifecycle.ConnectIsolatedPortal" && name != "project-lifecycle.EnsureOpennessUserGroup"
            && name != "project-lifecycle.ExecuteProjectScaffoldPrimitive" && name != "Attach" && name != "Disconnect"
            && name != "engineering-services.DisposeEngineeringTransaction"
            && name != "ReadState" && name != "ReadPortalProcessProjects" && name != "ReadPortalConnectReadiness"
            && name != "hardware-devices.HardwareLegacySearchInstalledGsdDevices";
        internal const string BlockPage = "plc-paging.ReadBlockPage";
        internal static bool IsReadOnly(string name) => name == BlockPage || name is "diagnostics.ReadProbePortalInfo" or "diagnostics.ReadProbeProjectTexts"
                or "diagnostics.ReadProbeSivarc" or "diagnostics.ExportProbeAlarmTextLists"
            || name == "hmi-unified.ExecuteUnifiedHmiMetadata"
            || name == "hmi-unified-exchange.ReleaseUnifiedReadCursor" || name == "project-lifecycle.ReadPortalInfo"
            || name == "project-lifecycle.ValidateAutomationContext" || name == "project-lifecycle.ReadProjectLifecycleBinding"
            || name == "engineering-services.ReadEngineeringTransaction" || name == "plc-analysis.ExportBlockDocument" || IsFamilyRead(name)
            || name=="SearchHardwareCatalog" || name=="PlanPlcExternalSourceImport" || name=="ReadState" || name=="ReadPortalProcessProjects"
            || name=="ReadPortalConnectReadiness" || name=="ReadWatchTableNames" || name=="ReadTechnologyObjects" || name=="ReadSoftwareInfo"
            || name=="ReadSoftwareTree" || name=="ReadExternalSourceNames" || name=="ListTags" || name=="ListUserConstants" || name=="ListSystemConstants"
            || name=="ReadBlockInfo" || name=="ReadTypeInfo" || name=="ReadBlocks" || name=="ReadTypes" || name=="ReadTagTableNames"
            || name=="ReadBlockHierarchy" || name=="ReadProjectTree" || name=="ListProjects";

        // The root operation names are the root rows of Facades, in table order (Facades is initialised earlier in this class).
        internal static readonly HashSet<string> Names = new HashSet<string>(
            Facades.Where(row => row.Prefix.Length == 0).SelectMany(row => row.Names), StringComparer.Ordinal);
    }
}
