using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.V4;
using static TiaMcp.Core.Protocol.V4.StageState;

namespace TiaMcp.Logic.V4
{
    public static class WriteStages
    {
        private delegate Stages Shape(StageState primary, JsonObject? data);

        private sealed class Profile(Func<StageState, JsonObject?, JsonElement, Stages?> evaluate, bool offline, Func<string, bool>? reads,
            params string?[] unstagedActions)
        {
            internal Profile(Shape shape, bool offline = false, Func<string, bool>? reads = null, params string?[] unstagedActions)
                : this((primary, data, _) => shape(primary, data), offline, reads, unstagedActions) { }

            internal bool IsRead(string action) => reads?.Invoke(action) == true;

            internal Stages? Evaluate(StageState primary, string? execution, JsonObject? data, JsonElement arguments)
            {
                if (offline && execution == "read-only") return null;
                if (unstagedActions.Length > 0 && Array.IndexOf(unstagedActions, Text(Evidence(data), "action")) >= 0) return null;
                return evaluate(primary, data, arguments);
            }
        }

        private static JsonObject? Evidence(JsonObject? data) => data?["evidence"] as JsonObject ?? data;
        private static Profile Offline(Shape shape, params string[] fileOnlyActions) => Offline(shape, null, fileOnlyActions);
        private static Profile Offline(Shape shape, Func<string, bool>? reads, params string?[] unstagedActions)
            => new((primary, data) => shape(primary, Evidence(data)), true, reads, unstagedActions);

        // Compound contracts have step reports in the payload, sometimes alongside a separate evidence object.
        private static Profile StepReport(Shape shape) => new((primary, data) => Consistent(primary, shape(primary, data)), offline: true);

        private static bool Read(string action) => action == "read";
        private static bool ReadOrList(string action) => action is "read" or "list";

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

            ["ApplyGenerationPlan"] = StepReport(Generation),
            ["BuildProjectScaffold"] = StepReport(Scaffold),
            ["BuildAndImportPlcArtifact"] = StepReport(BuildImport),
            ["ImportPlcBlockVerified"] = StepReport(VerifiedImport),
            ["SeedProjectFromReference"] = Offline(EngineeringWithoutReadback),
            ["RunToolTransaction"] = Offline(EngineeringWithoutReadback),
            ["ImportPlcTagTablesFromDirectory"] = Offline(EngineeringWithoutReadback),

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
            ["ManagePlcBlockDocuments"] = new(BlockDocuments, offline: true, reads: ReadOrList),
            ["ManagePlcBlockProtection"] = Offline(Engineering, Read),
            ["ManagePlcBlockWriteProtection"] = Offline(Engineering, Read),
            ["ManagePlcDocuments"] = Offline(Engineering, ReadOrList, "export"),
            ["ManagePlcExternalSources"] = Offline(Engineering, ReadOrList),
            ["ManagePlcSoftwareUnit"] = Offline(Engineering, ReadOrList),
            ["ManagePlcTableEntries"] = Offline(Engineering, Read),
            ["ManagePlcTagDefinition"] = Offline(Engineering, Read),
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
            ["ManageOpcUaInterface"] = Offline(Engineering, Read),
            ["ManagePlcAlarmTextList"] = Offline(Engineering, Read),
            ["ManagePlcSupervision"] = Offline(Engineering, action => action is "read" or "readComposition", "exportSettings"),
            ["SetOpcUaInterfaceEnabled"] = Offline(Engineering),

            // Technology objects and motion
            ["ConfigureMotionHardwareConnection"] = Offline(Engineering, Read),
            ["ImportTechnologyObject"] = Offline(Engineering),
            ["ImportTechnologyObjectsFromDirectory"] = Offline(Engineering),
            ["ManageMotionAxis"] = Offline(Engineering, Read),
            ["ManageTechnologyObject"] = Offline(Engineering, Read),

            // SINUMERIK and SIMOTION
            ["ImportSinumerikAlarmTexts"] = Offline(Engineering),
            ["InitializeSimotionScripting"] = Offline(WriteOnly),
            ["ManageSinumerikArchive"] = Offline(Engineering, "archive", "fAddressArchive"),
            ["ManageSinumerikSafetyMode"] = Offline(Engineering, Read),

            // Hardware, networks and addressing
            ["AttachDeviceNodeToSubnet"] = Offline(Engineering),
            ["CompileDevice"] = new(Compiler),
            ["ConnectDeviceNodesToProfinetSubnet"] = Offline(Engineering),
            ["CreateDevice"] = new(DeviceAdd, offline: true),
            ["CreateGsdDevice"] = Offline(Engineering),
            ["CreateHardwareCatalogDevice"] = new(DeviceAdd, offline: true),
            ["CreateHardwareDevice"] = new(DeviceAdd, offline: true),
            ["EnsureSubnet"] = Offline(Engineering),
            ["ExchangeSystemDiagnosticsSettings"] = Offline(Engineering, "export"),
            ["ImportDeviceAml"] = Offline(Engineering),
            ["ManageCommunicationConnection"] = Offline(Engineering),
            ["ManageDeviceServiceObjects"] = Offline(Engineering, Read, "export"),
            ["ManageDeviceUserGroup"] = Offline(ProjectData, Read),
            ["ManageHardwareObject"] = Offline(Engineering),
            ["ManageIoSystem"] = Offline(Engineering),
            ["ManageNetworkDomain"] = Offline(Engineering),
            ["ManagePortInterconnection"] = Offline(Engineering, Read),
            ["ManageTransferArea"] = Offline(Engineering),
            ["PlugDeviceItem"] = Offline(Engineering),
            ["SetDeviceAddress"] = Offline(Engineering),
            ["SetDeviceItemAttribute"] = Offline(Engineering),
            ["SetDeviceItemChannel"] = Offline(Engineering),
            // An already matching address reuses the pre-write observation as its verified "after" value.
            ["SetDeviceItemIoAddress"] = Offline(EngineeringWithoutReadback),
            ["SetPlcCpuSettings"] = Offline(Engineering),

            // Drives
            ["ManageDcbLibraries"] = Offline(Engineering, Read),
            ["ManageDccBlock"] = Offline(Engineering, Read),
            ["ManageDccChartInterface"] = Offline(Engineering, Read),
            ["ManageDccChartPartition"] = Offline(Engineering, Read),
            ["ManageDccPin"] = Offline(Engineering, Read),
            ["ManageDriveFunctions"] = Offline(Engineering, action => action is "read" or "readMotorConfiguration" or "readEncoderConfiguration"),
            ["ManageDriveHardwareModule"] = Offline(Engineering, Read),
            ["ManageDriveSafetyAcceptanceTest"] = Offline(Engineering, Read, "createProtocol"),
            ["ManageDriveSecurity"] = Offline(Engineering, Read),
            ["ManageDriveTelegrams"] = Offline(Engineering, action => action is "read" or "check"),
            ["ManageStartdriveParameter"] = Offline(Engineering, Read),
            ["ManageTechnologyExtensions"] = Offline(Engineering, action => action is "read" or "readPackages"),

            // Security and protection
            ["ManageDeviceUsers"] = Offline(Engineering, Read),
            ["ManagePasswordPolicy"] = Offline(Engineering, Read),
            ["ManagePlcCertificate"] = Offline(Engineering, action => action is "list" or "read" or "template", "export"),
            ["ManagePlcProtection"] = Offline(Engineering, Read),
            ["ManageProjectUserManagement"] = Offline(Engineering),
            ["ManageSyslogServers"] = Offline(Engineering, Read),
            ["ManageUmcUsers"] = Offline(Engineering, action => action is "read" or "checkConsistency"),
            ["ManageWatchForceTableWebAccess"] = Offline(Engineering, Read),
            ["SetPlcPutGetAccess"] = Offline(Engineering),

            // Safety
            ["ManagePlcSafety"] = Offline(Engineering, Read),
            ["ManageSafetyActivationTest"] = Offline(ProjectData, action => action is "read" or "checkValidity", "export", "generateReport"),
            ["ManageSafetyActivationTestGroup"] = Offline(ProjectData, Read),
            ["ManageSafetyFunction"] = Offline(ProjectData, action => action is "read" or "checkValidity" or "checkTraceValidity", "export"),
            ["ManageSafetyFunctionCondition"] = Offline(ProjectData, action => action is "read" or "checkValidity"),
            ["ManageSafetyGlobalSettings"] = Offline(WriteOnly, Read),

            // Project services
            ["ConnectProjectToWorkspace"] = Offline(ProjectData),
            ["CreateVersionControlWorkspace"] = Offline(ProjectData),
            ["ExchangeTestSuiteCase"] = Offline(ProjectData, "export"),
            ["ImportProjectTexts"] = Offline(Engineering),
            ["InvokeObject"] = Offline(Engineering),
            ["InvokeService"] = Offline(Engineering),
            ["ManageProjectCompilationSettings"] = Offline(ProjectData, Read),
            ["ManageProjectLanguage"] = Offline(Engineering, Read),
            ["ManageTeamcenterDataset"] = Offline(WriteOnly, action => action is "search", "download"),
            ["ManageTeamcenterWorkflow"] = Offline(WriteOnly, action => action is "readCustomAttributes"),
            ["ManageTestSuiteCase"] = Offline(ProjectData, action => action is "read" or "showInEditor"),
            ["SaveProjectCopy"] = new(Save),

            // HMI exchange and SiVArc
            ["CompileHmiDiagnostics"] = new(Compiler),
            ["DeleteHmiTag"] = Offline(Engineering),
            ["GenerateSivarc"] = Offline(Engineering),
            ["ImportHmiConnection"] = Offline(Engineering),
            ["ImportHmiScreen"] = Offline(Engineering),
            ["ImportHmiScreensFromDirectory"] = Offline(Engineering),
            ["ImportHmiTagTable"] = Offline(Engineering),
            ["ImportHmiTagTablesFromDirectory"] = Offline(Engineering),
            ["ManageSivarcBlockDefinition"] = Offline(Engineering, Read),
            ["ManageSivarcRule"] = Offline(Engineering),
            ["ManageSivarcRuleContainer"] = Offline(Engineering, Read),
            ["ManageSivarcScreenLayout"] = Offline(Engineering, "export"),
            ["ManageSivarcTableRule"] = Offline(Engineering, Read),
            ["UpgradeSivarcDefinitions"] = Offline(Engineering),

            // Classic HMI
            ["ManageClassicHmiCycle"] = Offline(Engineering, Read, "export"),
            ["ManageClassicHmiFolder"] = Offline(Engineering, Read),
            ["ManageClassicHmiGraphic"] = Offline(Engineering, ReadOrList, "export"),
            ["ManageClassicHmiScreenObject"] = Offline(Engineering, Read, "export"),
            ["ManageClassicHmiScript"] = Offline(Engineering, Read, "export"),
            ["ManageClassicHmiTextGraphicList"] = Offline(Engineering, action => action is "read" or "readEntries", "export"),

            // Unified HMI
            ["ApplyUnifiedHmiLayout"] = Offline(Engineering),
            ["ApplyUnifiedHmiScreenDesign"] = Offline(Engineering),
            ["ApplyUnifiedHmiTheme"] = Offline(Engineering),
            ["BindUnifiedHmiButtonPressedTag"] = Offline(Engineering),
            ["BindUnifiedHmiTagDynamization"] = Offline(Engineering),
            ["DeleteEmptyUnifiedHmiScreenGroup"] = Offline(Engineering),
            ["DeleteUnifiedHmiButtonEvent"] = Offline(Engineering),
            ["DeleteUnifiedHmiDynamization"] = Offline(Engineering),
            ["EnsureUnifiedHmiButtonAction"] = Offline(Engineering),
            ["EnsureUnifiedHmiButtonEventHandler"] = Offline(Engineering),
            ["EnsureUnifiedHmiConnection"] = Offline(Engineering),
            ["EnsureUnifiedHmiDynamization"] = Offline(Engineering),
            ["EnsureUnifiedHmiScreen"] = Offline(Engineering),
            ["EnsureUnifiedHmiScreenItem"] = Offline(Engineering),
            ["EnsureUnifiedHmiTag"] = Offline(Engineering),
            ["EnsureUnifiedHmiTagTable"] = Offline(Engineering),
            ["ExchangeUnifiedScriptModules"] = Offline(Engineering, "export"),
            ["ExchangeUnifiedTags"] = Offline(Engineering, "export"),
            ["ImportUnifiedEngineeringList"] = Offline(Engineering),
            ["ImportUnifiedOpcUaAlarms"] = Offline(Engineering, Read),
            ["ManageUnifiedDynamization"] = Offline(Engineering, Read),
            ["ManageUnifiedEngineeringObject"] = Offline(Engineering),
            ["ManageUnifiedEvent"] = Offline(Engineering, Read),
            ["ManageUnifiedHmiGroup"] = Offline(Engineering),
            ["ManageUnifiedListEntries"] = Offline(Engineering, Read),
            ["ManageUnifiedLoggingTag"] = Offline(Engineering, Read),
            ["ManageUnifiedObjectParts"] = Offline(Engineering, Read),
            ["ManageUnifiedOpcUaAlarmType"] = Offline(Engineering),
            ["ManageUnifiedPlantNode"] = Offline(Engineering),
            ["ManageUnifiedScreenItem"] = Offline(Engineering, ReadOrList),
            ["ManageUnifiedScreenLayout"] = Offline(Engineering, Read),
            ["SetUnifiedGlobalScript"] = Offline(ScriptImport),
            ["SetUnifiedHmiButtonEventScriptCode"] = Offline(Engineering),
            ["SetUnifiedHmiRuntimeState"] = Offline(Engineering),
            ["SetUnifiedLogDuration"] = Offline(Engineering),
            ["SetUnifiedMultilingualProperty"] = Offline(Engineering),
            ["SetUnifiedObjectProperties"] = Offline(Engineering),
            ["SetUnifiedPlantObject"] = Offline(Engineering),
            ["SetUnifiedRuntimeSettings"] = Offline(Engineering),

            // Library contents
            ["CreateLibraryMasterCopy"] = Offline(ProjectData),
            ["ImportLibraryTypeDocuments"] = Offline(ProjectData),
            ["ManageLibraryFolder"] = Offline(ProjectData, Read),
            ["ManageLibraryMasterCopy"] = Offline(Engineering, action => action is "read" or "compare"),
            ["ManageLibraryType"] = Offline(Engineering),
            ["ManageLibraryTypeVersion"] = Offline(Engineering, action => action is "read" or "findInstances"),
            ["SynchronizeLibrary"] = Offline(Engineering),

            ["InvokeUnifiedOpenPipe"] = Offline(Online),
            ["SetPlcWebOperatingMode"] = Offline(Online),
            ["WritePlcWebVars"] = Offline(Online),
            ["WriteUnifiedRuntimeTags"] = Offline(Online),
            ["WritePlcSimAdvancedTags"] = Offline(Online),
            ["ManageOnlineDriveFunctions"] = Offline(Online, Read),
            ["ManagePlcDataBlockSnapshot"] = new(DataBlockSnapshot, offline: true, reads: Read),
            ["SetPlcWatchTableModifyValue"] = Offline(WatchTableValue),
            ["UploadStationFromPlc"] = Offline(StationUpload),
            ["UploadDeviceParameters"] = Offline(ProjectData),
            ["CreateProject"] = Offline(ProjectData),
            ["ManageMultiuserSession"] = Offline(WriteOnly, HostBehavior.IsMultiuserRead),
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
        private const string Simulator = "Changes only the lifecycle of a PLCSIM Advanced instance; no project data or PLC value.";
        private const string TestRun = "Runs tests; the verdict is in data, not in a write stage.";
        private const string ExternalProcess = "Runs an external companion process whose effects are not observed.";
        private const string BatchForward = "Runs other tools; each item carries that tool's own result and stages.";
        private const string ProjectRetrieval = "Restores a saved archive into a new project directory and opens it; existing engineering data is unchanged.";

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
            ["ExtractComponentLibrary"] = HostState,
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

            ["ExchangePlcSupervisions"] = ActionNotInResult,
            ["ExchangeMotionCamData"] = ActionNotInResult,
            ["ManageDccChart"] = ActionNotInResult,

            ["DownloadPlcToFolder"] = FileOutput,
            ["GeneratePlcLoadableFile"] = FileOutput,
            ["ManagePlcSimAdvancedInstance"] = Simulator,
            ["RunTestSuiteCase"] = TestRun,
            ["RunPlcTestLibrary"] = TestRun,
            ["RunPlcSimAdvancedTestScenario"] = TestRun,
            ["RunPlcCompanionTool"] = ExternalProcess,
            ["ApplyToolBatch"] = BatchForward,
            ["RetrieveProjectArchive"] = ProjectRetrieval,
        };

        internal static IEnumerable<string> Tools => Profiles.Keys;

        internal static bool IsReadAction(string tool, string action) =>
            Profiles.TryGetValue(tool, out var profile) && profile.IsRead(action);

        public static JsonNode Stamp(JsonObject envelope) => Stamp(envelope, default);

        public static JsonNode Stamp(JsonObject envelope, JsonElement arguments)
        {
            if (envelope["meta"] is JsonObject meta && meta["stages"] == null && (string?)meta["tool"] is string tool
                && For(tool, envelope, arguments) is { } stages)
                return EnvelopeMutation.WithStages(envelope, stages);
            return envelope;
        }

        public static Stages? For(string tool, JsonObject envelope) => For(tool, envelope, default);

        public static Stages? For(string tool, JsonObject envelope, JsonElement arguments)
        {
            var meta = envelope["meta"];
            if (!Profiles.TryGetValue(tool, out var profile) || (string?)meta?["tool"] != tool) return null;
            var primary = FromOutcome((string?)meta?["outcome"]);
            return primary.HasValue ? profile.Evaluate(primary.Value, (string?)meta?["execution"], envelope["data"] as JsonObject, arguments) : null;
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

        private static readonly string[] VerificationFlags = ["verified", "verifiedAbsent", "bindingVerified", "verificationSuccess", "readbackVerified"];

        private static bool? Flag(JsonObject? evidence, string key)
            => evidence?[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

        private static string? Text(JsonObject? evidence, string key)
            => evidence?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        private static bool AllVerified(JsonNode? results)
            => results is JsonArray { Count: > 0 } rows && rows.All(row => Flag(row as JsonObject, "verified") == true);

        private static StageState Readback(StageState write, JsonObject? evidence, bool positive = false)
        {
            if (write == NotDone || evidence == null || Flag(evidence, "readbackFailed") == true) return NotDone;
            foreach (string key in VerificationFlags)
            {
                var flag = Flag(evidence, key);
                if (flag == false) return NotDone;
                positive |= flag == true;
            }
            if (evidence.TryGetPropertyValue("writeResults", out var results))
            {
                return AllVerified(results) ? Done : NotDone;
            }
            return positive ? Done : NotDone;
        }

        // An unchanged script can verify against the original export before any import.
        private static Stages ScriptImport(StageState write, JsonObject? evidence)
            => Engineering(write, Flag(evidence, "importAttempted") == true ? evidence : null);

        private static Stages Engineering(StageState write, JsonObject? evidence) => new(write, Readback(write, evidence), NotDone, NotDone, NotDone, NotDone);
        private static Stages DeviceAdd(StageState write, JsonObject? data)
            => new(write, write != NotDone && Text(data, "status") == "created-verified" ? Done : NotDone, NotDone, NotDone, NotDone, NotDone);
        private static Stages ProjectData(StageState write, JsonObject? evidence)
            => ProjectData(write, Readback(write, evidence));
        private static Stages ProjectData(StageState write, StageState readback)
            => new(write, readback, NotApplicable, NotDone, NotApplicable, NotApplicable);
        private static Stages Online(StageState write, JsonObject? evidence)
            => new(write, Readback(write, evidence, AllVerified(evidence?["items"])), NotApplicable, NotApplicable, NotApplicable, NotDone);
        private static string? Action(JsonObject? evidence, JsonElement arguments)
        {
            var action = Text(evidence, "action");
            if (action == null && arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var requested)
                && requested.ValueKind == JsonValueKind.String) action = requested.GetString();
            return action;
        }
        private static Stages? BlockDocuments(StageState write, JsonObject? data, JsonElement arguments)
        {
            var evidence = Evidence(data);
            if (Action(evidence, arguments) != "import") return null;
            var readback = write != NotDone && Flag(evidence, "sdDocumentsMatch") == true ? Done : NotDone;
            return new Stages(write, readback, NotDone, NotDone, NotDone, NotDone);
        }
        private static Stages? DataBlockSnapshot(StageState write, JsonObject? data, JsonElement arguments)
        {
            var evidence = Evidence(data);
            return Action(evidence, arguments) switch {
                "createSnapshot" => ProjectData(write, evidence),
                "loadSnapshotAsActualValues" or "loadStartValuesAsActualValues" => Online(write, evidence),
                _ => null
            };
        }
        private static Stages WatchTableValue(StageState write, JsonObject? evidence)
            => ProjectData(write, Flag(evidence, "readbackVerified") == true ? Readback(write, evidence, positive: true) : NotDone);
        private static Stages StationUpload(StageState write, JsonObject? evidence)
            => ProjectData(write, write != NotDone && Flag(evidence, "operationSuccess") == true
                && !string.IsNullOrEmpty(Text(evidence, "uploadedStation")) ? Done : NotDone);
        private static Stages WriteOnly(StageState write, JsonObject? evidence)
            => new(write, Readback(write, evidence), NotApplicable, NotApplicable, NotApplicable, NotApplicable);
        private static Stages Save(StageState save, JsonObject? _) => new(NotApplicable, NotApplicable, NotApplicable, save, NotApplicable, NotApplicable);

        private static Stages EngineeringWithoutReadback(StageState write, JsonObject? _) => new(write, NotDone, NotDone, NotDone, NotDone, NotDone);
        private static Stages Compiler(StageState compile, JsonObject? _) => new Stages(NotApplicable, NotApplicable, compile, NotDone, NotDone, NotDone);

        private static Stages Consistent(StageState primary, Stages stages)
        {
            StageState Normalize(StageState state) => primary switch {
                NotDone when state != NotApplicable => NotDone,
                Done when state is Failed or Partial or Unknown => NotDone,
                _ => state
            };
            if (primary == Unknown && !new[] { stages.Write, stages.Readback, stages.Compile, stages.Save, stages.Download, stages.Behavior }.Contains(Unknown))
                return new Stages(Unknown, stages.Readback, stages.Compile, stages.Save, stages.Download, stages.Behavior);
            if (primary is not (Done or NotDone)) return stages;
            return new Stages(Normalize(stages.Write), Normalize(stages.Readback), Normalize(stages.Compile),
                Normalize(stages.Save), Normalize(stages.Download), Normalize(stages.Behavior));
        }

        private static StageState GenerationStep(JsonObject row) => Text(row, "status") switch {
            "succeeded" => Done,
            "partial" => Partial,
            "failed" or "diverged" or "effect-diverged" => Failed,
            "unknown" => Unknown,
            "read-failed" => (string?)row["result"]?["meta"]?["execution"] is "read-only" or "not-started" ? NotDone : Unknown,
            _ => NotDone
        };

        private static StageState Aggregate(IEnumerable<StageState> rows)
        {
            var states = rows.ToHashSet();
            if (states.Contains(Unknown)) return Unknown;
            if (states.Count == 1 && states.Contains(Done)) return Done;
            if (states.Contains(Done) || states.Contains(Partial)) return Partial;
            return states.Contains(Failed) ? Failed : NotDone;
        }

        private static Stages Generation(StageState primary, JsonObject? data)
        {
            var steps = (data?["steps"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
            var groups = steps.ToLookup(row => Text(row, "tool") switch {
                "CompilePlcDiagnostics" => "compile",
                "SaveProject" => "save",
                "PublishGenerationRecord" or "ArchiveSavedProject" => "ignored",
                _ => "write"
            }, GenerationStep);
            return new Stages(Aggregate(groups["write"]), NotDone, Aggregate(groups["compile"]), Aggregate(groups["save"]), NotDone, NotDone);
        }

        private static Stages Scaffold(StageState primary, JsonObject? data)
        {
            if (data?["steps"] is not JsonArray steps) return EngineeringWithoutReadback(primary, null);
            var groups = steps.OfType<JsonObject>().ToLookup(row => Text(row, "step") switch {
                "compile" => "compile", "save" => "save", _ => "write"
            }, row => Text(row, "status"));
            StageState Result(string group) => groups[group].Contains("failed") ? Unknown : groups[group].Contains("ok") ? Done : NotDone;
            return new Stages(Result("write"), NotDone, Result("compile"), Result("save"), NotDone, NotDone);
        }

        private static Stages BuildImport(StageState primary, JsonObject? data)
        {
            var compile = NotDone;
            if (data?["compile"] is JsonObject report)
                compile = NativeResultState.CompileSucceeded(Text(report, "state"), (int?)report["errorCount"]) ? Done : Failed;
            var write = primary == Partial && compile == Failed && data?["failed"] is null or JsonArray { Count: 0 } ? Done : primary;
            return new Stages(write, NotDone, compile, NotDone, NotDone, NotDone);
        }

        private static Stages VerifiedImport(StageState primary, JsonObject? data)
        {
            var evidence = Evidence(data);
            bool imported = Flag(evidence, "importReturned") == true;
            var compile = NotDone;
            if (Flag(evidence, "compileRequested") == true)
            {
                if (Flag(evidence, "compileReturned") == true)
                    compile = Text(evidence, "compileState") == "Error" || (int?)evidence?["compileErrorCount"] > 0 ? Failed : Done;
                else if (imported && primary == Unknown) compile = Unknown;
            }
            var write = imported && (primary != Failed || compile == Failed) ? Done : primary;
            return new Stages(write, Readback(primary, evidence), compile, NotDone, NotDone, NotDone);
        }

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
