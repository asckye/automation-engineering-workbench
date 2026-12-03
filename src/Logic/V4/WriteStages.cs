using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static TiaMcp.Logic.V4.StageState;

namespace TiaMcp.Logic.V4
{
    public static class WriteStages
    {
        private delegate Stages Shape(StageState primary, JsonObject? data);

        private sealed class Profile(Shape shape, bool useEvidence = false, params string[] fileOnlyActions)
        {
            internal Stages? Evaluate(StageState primary, string? execution, JsonObject? data)
            {
                if (!useEvidence) return shape(primary, data);
                if (execution == "read-only") return null;
                var evidence = data?["evidence"] as JsonObject ?? data;
                if (fileOnlyActions.Length > 0 && evidence?["action"] is JsonValue value
                    && value.TryGetValue<string>(out var action) && Array.IndexOf(fileOnlyActions, action) >= 0) return null;
                return shape(primary, evidence);
            }
        }

        private static Profile Offline(Shape shape, params string[] fileOnlyActions) => new(shape, true, fileOnlyActions);

        private static readonly IReadOnlyDictionary<string, Profile> Profiles = new Dictionary<string, Profile>(StringComparer.Ordinal)
        {
            ["ImportPlcBlock"] = new(SingleImport),
            ["ImportPlcType"] = new(SingleImport),
            ["ImportPlcTagTable"] = new(SingleImport),
            ["ImportPlcBlocksFromDirectory"] = new(EngineeringWithoutReadback),
            ["ImportPlcProgramFromDirectory"] = new(EngineeringWithoutReadback),
            ["RepairAndReimportPlcBlock"] = new(Repair),
            ["CompilePlcSoftware"] = new(Compiler),
            ["CompilePlcDiagnostics"] = new(Compiler),
            ["SaveProject"] = new(Save),
            ["DownloadPlc"] = new((download, _) => new Stages(NotApplicable, NotDone, NotApplicable, NotApplicable, download, NotDone)),

            // PLC software and organisation
            ["CreatePlcBlockGroup"] = Offline(Engineering),
            ["CreatePlcInstanceDb"] = Offline(Engineering),
            ["CreatePlcTag"] = Offline(Engineering),
            ["CreatePlcTagTable"] = Offline(Engineering),
            ["CreatePlcTypeGroup"] = Offline(Engineering),
            ["CreatePlcUserConstant"] = Offline(Engineering),
            ["DeleteEmptyPlcBlockGroup"] = Offline(Engineering),
            ["DeletePlcBlock"] = Offline(Engineering),
            ["DeletePlcExternalSource"] = Offline(Engineering),
            ["DeletePlcTagTable"] = Offline(Engineering),
            ["DeletePlcType"] = Offline(Engineering),
            ["ExchangeCfcCharts"] = Offline(Engineering, "export", "selectiveExport", "exportInstructionData"),
            ["GenerateBlocksFromExternalSource"] = Offline(Engineering),
            ["ImportPlcBlockDocuments"] = Offline(Engineering),
            ["ImportPlcBlocksDocuments"] = Offline(Engineering),
            ["ImportPlcExternalSource"] = Offline(Engineering),
            ["ImportPlcWatchTableOffline"] = Offline(Engineering),
            ["ManagePlcBlockProtection"] = Offline(Engineering),
            ["ManagePlcBlockWriteProtection"] = Offline(Engineering),
            ["ManagePlcDocuments"] = Offline(Engineering, "export"),
            ["ManagePlcExternalSources"] = Offline(Engineering),
            ["ManagePlcSoftwareUnit"] = Offline(Engineering),
            ["ManagePlcTableEntries"] = Offline(Engineering),
            ["ManagePlcTagDefinition"] = Offline(Engineering),
            ["ManagePlcUserGroup"] = Offline(Engineering),
            ["MovePlcBlockToGroup"] = Offline(Engineering),
            ["SetPlcProgram"] = Offline(Engineering),
            ["SetPlcUnitObjectAccess"] = Offline(Engineering),

            // Alarms, supervision and OPC UA
            ["ExchangePlcAlarmTextLists"] = Offline(Engineering, "export"),
            ["ImportAlarmClasses"] = Offline(Engineering),
            ["ImportAlarmTextLists"] = Offline(Engineering),
            ["ImportOpcUaInterface"] = Offline(Engineering),
            ["ImportPlcAlarmInstanceTexts"] = Offline(Engineering),
            ["ManageOpcUaAccessControl"] = Offline(Engineering),
            ["ManageOpcUaInterface"] = Offline(Engineering),
            ["ManagePlcAlarmTextList"] = Offline(Engineering),
            ["ManagePlcSupervision"] = Offline(Engineering, "exportSettings"),
            ["SetOpcUaInterfaceEnabled"] = Offline(Engineering),

            // Technology objects and motion
            ["ConfigureMotionHardwareConnection"] = Offline(Engineering),
            ["ImportTechnologyObject"] = Offline(Engineering),
            ["ImportTechnologyObjectsFromDirectory"] = Offline(Engineering),
            ["ManageMotionAxis"] = Offline(Engineering),
            ["ManageTechnologyObject"] = Offline(Engineering),

            // SINUMERIK and SIMOTION
            ["ImportSinumerikAlarmTexts"] = Offline(Engineering),
            ["InitializeSimotionScripting"] = Offline(WriteOnly),
            ["ManageSinumerikArchive"] = Offline(Engineering, "archive", "fAddressArchive"),
            ["ManageSinumerikSafetyMode"] = Offline(Engineering),

            // Hardware, networks and addressing
            ["AttachDeviceNodeToSubnet"] = Offline(Engineering),
            ["CompileDevice"] = new(Compiler),
            ["ConnectDeviceNodesToProfinetSubnet"] = Offline(Engineering),
            ["CreateDevice"] = Offline(Engineering),
            ["CreateGsdDevice"] = Offline(Engineering),
            ["CreateHardwareCatalogDevice"] = Offline(Engineering),
            ["CreateHardwareDevice"] = Offline(Engineering),
            ["EnsureSubnet"] = Offline(Engineering),
            ["ExchangeSystemDiagnosticsSettings"] = Offline(Engineering, "export"),
            ["ImportDeviceAml"] = Offline(Engineering),
            ["ManageCommunicationConnection"] = Offline(Engineering),
            ["ManageDeviceServiceObjects"] = Offline(Engineering, "export"),
            ["ManageDeviceUserGroup"] = Offline(ProjectData),
            ["ManageHardwareObject"] = Offline(Engineering),
            ["ManageIoSystem"] = Offline(Engineering),
            ["ManageNetworkDomain"] = Offline(Engineering),
            ["ManagePortInterconnection"] = Offline(Engineering),
            ["ManageTransferArea"] = Offline(Engineering),
            ["PlugDeviceItem"] = Offline(Engineering),
            ["SetDeviceAddress"] = Offline(Engineering),
            ["SetDeviceItemAttribute"] = Offline(Engineering),
            ["SetDeviceItemChannel"] = Offline(Engineering),
            // An already matching address reuses the pre-write observation as its verified "after" value.
            ["SetDeviceItemIoAddress"] = Offline(EngineeringWithoutReadback),
            ["SetPlcCpuSettings"] = Offline(Engineering),

            // Drives
            ["ManageDcbLibraries"] = Offline(Engineering),
            ["ManageDccBlock"] = Offline(Engineering),
            ["ManageDccChartInterface"] = Offline(Engineering),
            ["ManageDccChartPartition"] = Offline(Engineering),
            ["ManageDccPin"] = Offline(Engineering),
            ["ManageDriveFunctions"] = Offline(Engineering),
            ["ManageDriveHardwareModule"] = Offline(Engineering),
            ["ManageDriveSafetyAcceptanceTest"] = Offline(Engineering, "createProtocol"),
            ["ManageDriveSecurity"] = Offline(Engineering),
            ["ManageDriveTelegrams"] = Offline(Engineering),
            ["ManageStartdriveParameter"] = Offline(Engineering),
            ["ManageTechnologyExtensions"] = Offline(Engineering),

            // Security and protection
            ["ManageDeviceUsers"] = Offline(Engineering),
            ["ManagePasswordPolicy"] = Offline(Engineering),
            ["ManagePlcCertificate"] = Offline(Engineering, "export"),
            ["ManagePlcProtection"] = Offline(Engineering),
            ["ManageProjectUserManagement"] = Offline(Engineering),
            ["ManageSyslogServers"] = Offline(Engineering),
            ["ManageUmcUsers"] = Offline(Engineering),
            ["ManageWatchForceTableWebAccess"] = Offline(Engineering),
            ["SetPlcPutGetAccess"] = Offline(Engineering),

            // Safety
            ["ManagePlcSafety"] = Offline(Engineering),
            ["ManageSafetyActivationTest"] = Offline(ProjectData, "export", "generateReport"),
            ["ManageSafetyActivationTestGroup"] = Offline(ProjectData),
            ["ManageSafetyFunction"] = Offline(ProjectData, "export"),
            ["ManageSafetyFunctionCondition"] = Offline(ProjectData),
            ["ManageSafetyGlobalSettings"] = Offline(WriteOnly),

            // Project services
            ["ConnectProjectToWorkspace"] = Offline(ProjectData),
            ["CreateVersionControlWorkspace"] = Offline(ProjectData),
            ["ExchangeTestSuiteCase"] = Offline(ProjectData, "export"),
            ["ImportProjectTexts"] = Offline(Engineering),
            ["InvokeObject"] = Offline(Engineering),
            ["InvokeService"] = Offline(Engineering),
            ["ManageProjectCompilationSettings"] = Offline(ProjectData),
            ["ManageProjectLanguage"] = Offline(Engineering),
            ["ManageTeamcenterDataset"] = Offline(WriteOnly, "download"),
            ["ManageTeamcenterWorkflow"] = Offline(WriteOnly),
            ["ManageTestSuiteCase"] = Offline(ProjectData),
            ["SaveProjectCopy"] = new(Save),
        };

        private const string Session = "Session, discovery or environment call; it changes no engineering data.";
        private const string Forward = "Forwards to another tool; the result carries that tool's stages.";
        private const string HostState = "Changes only this service's files, handles or worker process.";
        private const string Check = "Runs a check or self-test; it changes no project data.";
        private const string Refused = "Refuses every call; no API exists.";
        private const string WorkspaceExport = "Exports project objects to workspace files; WorkspaceToProject is refused.";
        private const string LibraryLifecycle = "Opens, closes, saves or archives global library files; not a project change.";
        private const string FileOutput = "Writes files outside the project; the project is unchanged.";
        private const string ActionNotInResult = "The result does not identify the action that distinguishes a file export from a project change.";

        internal static readonly IReadOnlyDictionary<string, string> NoStages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["InitializeEnvironment"] = Session,
            ["CheckProductUpdate"] = Session,
            ["GetEnvironmentDiagnostics"] = Session,
            ["ConnectIsolatedPortal"] = Session,
            ["ConnectPortal"] = Session,
            ["DisconnectPortal"] = Session,
            ["EnsureOpennessUserGroup"] = Session,
            ["GetSessionState"] = Session,
            ["ListPortalProcessProjects"] = Session,
            ["AttachOpenProject"] = Session,
            ["OpenProject"] = Session,
            ["CloseProject"] = Session,
            ["PreviewToolCall"] = Session,
            ["ManageTeamcenterConnection"] = Session,

            ["CallTool"] = Forward,

            ["ClearExportHandles"] = HostState,
            ["DeleteExportHandle"] = HostState,
            ["RestartOpennessWorker"] = HostState,
            ["SaveExportContent"] = HostState,
            ["StageImportFiles"] = HostState,
            ["CleanupStagedImportFiles"] = HostState,
            ["ManageStandardPackage"] = HostState,
            ["ManageMachineDescription"] = HostState,
            ["ManageGenerationArtifacts"] = HostState,
            ["PublishGenerationRecord"] = HostState,
            ["ManagePlcTestLibrary"] = HostState,

            ["RunCapabilitySelfTest"] = Check,
            ["RunHmiActionScriptRecipeSafetySelfTest"] = Check,
            ["RunOnlineMonitoringSafetySelfTest"] = Check,
            ["RunClassicHmiOfflineValidationSuite"] = Check,
            ["RunClassicHmiTemporaryImportPreflight"] = Check,
            ["RunHmiTemplatePlcSyncPrecheckSuite"] = Check,
            ["RunOfflineReleaseValidationSuite"] = Check,

            ["ImportMasterCopyFromGlobalLibrary"] = Refused,

            ["SynchronizeVersionControlWorkspace"] = WorkspaceExport,

            ["ManageGlobalLibrary"] = LibraryLifecycle,

            ["ExportHmiConnection"] = FileOutput,
            ["ExportHmiProgram"] = FileOutput,
            ["ExportHmiScreen"] = FileOutput,
            ["ExportHmiTagTable"] = FileOutput,
            ["WriteClassicHmiMinimalPackageFiles"] = FileOutput,
            ["ExportUnifiedEngineeringList"] = FileOutput,
            ["ManageUnifiedCwcPackage"] = FileOutput,
            ["ExportDeviceAml"] = FileOutput,
            ["ManageHardwareUtilities"] = FileOutput,
            ["ExportAlarmClasses"] = FileOutput,
            ["ExportAlarmInstanceTexts"] = FileOutput,
            ["ExportAlarmTextLists"] = FileOutput,
            ["ConvertEngineeringTable"] = FileOutput,
            ["InstantiatePlcTemplates"] = FileOutput,
            ["PatchPlcBlockDocument"] = FileOutput,
            ["ExportOpcUaInterface"] = FileOutput,
            ["GenerateOpcUaModelledInterface"] = FileOutput,
            ["ExportPlcBlock"] = FileOutput,
            ["ExportPlcBlockDocuments"] = FileOutput,
            ["ExportPlcBlocks"] = FileOutput,
            ["ExportPlcBlocksDocuments"] = FileOutput,
            ["ExportPlcProDiagInfo"] = FileOutput,
            ["ExportPlcTagTable"] = FileOutput,
            ["ExportPlcTagTables"] = FileOutput,
            ["ExportPlcType"] = FileOutput,
            ["ExportPlcTypes"] = FileOutput,
            ["ExportPlcWatchTable"] = FileOutput,
            ["ExportPlcWatchTablesToDirectory"] = FileOutput,
            ["ExportScadaData"] = FileOutput,
            ["GeneratePlcSourceFromBlocks"] = FileOutput,
            ["RenderPlcBlock"] = FileOutput,
            ["RenderPlcProgramAtlas"] = FileOutput,
            ["WritePlcSclSourceFile"] = FileOutput,
            ["ExportTechnologyObject"] = FileOutput,
            ["ExportTechnologyObjectsToDirectory"] = FileOutput,
            ["ArchiveSavedProject"] = FileOutput,
            ["ExportProjectTexts"] = FileOutput,
            ["BuildReleaseHandoffArtifacts"] = FileOutput,
            ["ExportPlcTestReport"] = FileOutput,
            ["GenerateAcceptanceReport"] = FileOutput,
            ["GenerateErrorReport"] = FileOutput,
            ["ExportSafetyPrintout"] = FileOutput,
            ["AuditEngineeringExports"] = FileOutput,
            ["GeneratePlcDocumentation"] = FileOutput,
            ["RenderPlcBlockDocument"] = FileOutput,
            ["RenderPlcVisualDiff"] = FileOutput,
            ["ScanPlcSourceAnnotations"] = FileOutput,
            ["ManagePlcGitRepository"] = FileOutput,

            ["ManagePlcBlockDocuments"] = ActionNotInResult,
            ["ExchangePlcSupervisions"] = ActionNotInResult,
            ["ExchangeMotionCamData"] = ActionNotInResult,
            ["ManageDccChart"] = ActionNotInResult,
        };

        internal static IEnumerable<string> Tools => Profiles.Keys;

        public static JsonNode Stamp(JsonObject envelope)
        {
            if (envelope["meta"] is JsonObject meta && meta["stages"] == null && (string?)meta["tool"] is string tool && For(tool, envelope) is { } stages)
                return EnvelopeMutation.WithStages(envelope, stages);
            return envelope;
        }

        public static Stages? For(string tool, JsonObject envelope)
        {
            var meta = envelope["meta"];
            if (!Profiles.TryGetValue(tool, out var profile) || (string?)meta?["tool"] != tool) return null;
            var primary = FromOutcome((string?)meta?["outcome"]);
            return primary.HasValue ? profile.Evaluate(primary.Value, (string?)meta?["execution"], envelope["data"] as JsonObject) : null;
        }

        private static StageState? FromOutcome(string? outcome) => outcome switch {
            "succeeded" => Done,
            "failed" => Failed,
            "partial" => Partial,
            "unknown" => Unknown,
            "rejected-before-operation" or "read-failed" => NotDone,
            _ => null
        };

        private static Stages SingleImport(StageState write, JsonObject? data)
        {
            var readback = write != NotDone && data?["evidence"]?["verifiedAbsent"] is JsonValue proof && proof.TryGetValue<bool>(out var absent) && absent
                ? Done : NotDone;
            return new Stages(write, readback, NotDone, NotDone, NotDone, NotDone);
        }

        private static StageState Readback(StageState write, JsonObject? evidence)
        {
            bool? Flag(string key) => evidence?[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
            var verified = Flag("verified");
            var absent = Flag("verifiedAbsent");
            return write != NotDone && verified != false && absent != false && (verified == true || absent == true) ? Done : NotDone;
        }

        private static Stages Engineering(StageState write, JsonObject? evidence) => new(write, Readback(write, evidence), NotDone, NotDone, NotDone, NotDone);
        private static Stages ProjectData(StageState write, JsonObject? evidence)
            => new(write, Readback(write, evidence), NotApplicable, NotDone, NotApplicable, NotApplicable);
        private static Stages WriteOnly(StageState write, JsonObject? evidence)
            => new(write, Readback(write, evidence), NotApplicable, NotApplicable, NotApplicable, NotApplicable);
        private static Stages Save(StageState save, JsonObject? _) => new(NotApplicable, NotApplicable, NotApplicable, save, NotApplicable, NotApplicable);

        private static Stages EngineeringWithoutReadback(StageState write, JsonObject? _) => new(write, NotDone, NotDone, NotDone, NotDone, NotDone);
        private static Stages Compiler(StageState compile, JsonObject? _) => new Stages(NotApplicable, NotApplicable, compile, NotDone, NotDone, NotDone);

        private static Stages Repair(StageState aggregate, JsonObject? data)
        {
            StageState Item(string tool)
            {
                var row = (data?["items"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(item => (string?)item["tool"] == tool);
                if (row == null || (string?)row["status"] == "not-started" || aggregate == NotDone) return NotDone;
                var state = FromOutcome((string?)row["result"]?["meta"]?["outcome"]) ?? NotDone;
                return aggregate == Done && state != Done ? NotDone : state;
            }

            var write = Item("ImportPlcBlock");
            var compile = Item("CompilePlcDiagnostics");
            if (aggregate == Unknown && write != Unknown && compile != Unknown)
            {
                // An interrupted batch may retain only earlier child results. Attribute the uncertainty to the last evidenced stage.
                if (compile != NotDone) compile = Unknown;
                else write = Unknown;
            }
            return new Stages(write, NotDone, compile, NotDone, NotDone, NotDone);
        }
    }
}
