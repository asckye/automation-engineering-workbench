using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    public sealed partial class PlcOrganisationOperations
    {
        internal readonly string organisationWorkerIdentity = Guid.NewGuid().ToString("N");
        public Func<SeedHmiRequest, PlcSeedHmiReply>? SeedReferenceHmiImport { get; set; }
        public PlcSeedHmiReply SeedReferenceHmi(SeedHmiRequest request, bool dryRun = false)
        {
            Check();
            if (dryRun) throw new ArgumentException("Seed imports have no preview operation.");
            if (SeedReferenceHmiImport != null) return SeedReferenceHmiImport(request);
            var reply = ExecuteHmi(new HmiRequest {
                Operation = request.Kind == "tagTables" ? "ImportHmiTagTablesFromDirectory" : request.Kind == "screens" ? "ImportHmiScreensFromDirectory"
                    : throw new ArgumentException("Unknown seed HMI import kind."),
                SoftwarePath = request.SoftwarePath, FolderPath = request.FolderPath, Dir = request.Directory, Overwrite = true, DryRun = false
            }, false);
            if (reply.Failure != null) throw new PlcSoftwareException(reply.Failure.Code, reply.Failure.Message);
            var batch = (HmiImportBatch)reply.Value!;
            return new PlcSeedHmiReply { Imported = batch.Imported,
                Failed = batch.Failed.Select(f => new PlcSeedImportFailure { Path = f.Path, Error = f.Error }).ToList(), Meta = batch.Meta };
        }

        public Func<object, bool, bool, PlcCompilerEvidence>? CollectPlcCompilerEvidence { get; set; }
        public Func<PlcSoftwareRequest, PlcVerifiedCandidate>? ValidatePlcVerifiedCandidate { get; set; }
        public Func<PlcVerifiedExecution, string>? ExecutePlcVerifiedWorkflow { get; set; }
        public IPlcOrganisationSession? EngineeringPlcOrganisationSession { get; set; }
        public Func<Dictionary<string, object?>, string>? OrganisationEvidenceJson { get; set; }
        public Action<Exception>? OrganisationExportFailure { get; set; }
        public Action<Exception, string>? OrganisationLogFailure { get; set; }

        // Only BuildAndImportPlcArtifact carries a replacement plan; the other artifact callers keep their behaviour.
        private static string? ArtifactPlan(PlcSoftwareRequest request) =>
            request.Operation == "BuildAndImportPlcArtifact" ? request.ExpectedPlanHash : null;

        private PlcOrganisationAdapter CreateOrganisationAdapter() =>
            new PlcOrganisationAdapter(EngineeringPlcOrganisationSession ?? new PlcSessionPort(domains));

        private void DispatchOrganisationRequest(PlcSoftwareRequest request, bool dryRun, PlcOrganisationAdapter adapter, PlcSoftwareReply reply)
        {
            Func<object, bool, PlcCompilerEvidence> compilerEvidence = (result, diagnose) =>
                CollectPlcCompilerEvidence!(PlcOrganisationAdapter.ObserveCompiler((Siemens.Engineering.Compiler.CompilerResult)result),
                    diagnose, request.Operation == "ImportPlcBlockVerified");
            HardwareAddressingReply? step = null;
            switch (request.Operation)
            {
#if PLC_UNITS
                case "ListPlcSoftwareUnits": step = adapter
                    .ReadPlcSoftwareUnits(request.SoftwarePath, request.UnitName, request.UnitKind, request.IncludeBlocks, request.Offset, request.Limit);
                break;
                case "ManagePlcSoftwareUnit": step = adapter
                    .ManagePlcSoftwareUnit(request.SoftwarePath, request.Action, request.Name, request.RelatedUnit, request.RelationType, request
                        .Properties, dryRun, request.UnitKind, request.Comments, request.LibraryName, request.MasterCopyPath, request.CopyMode, request
                        .ValidationError);
                break;
                case "SetPlcUnitObjectAccess": step = adapter
                    .SetPlcUnitObjectAccess(request.SoftwarePath, request.UnitName, request.Kind, request.Path, request.Access, dryRun); break;
#endif
#if PLC_INTEGRITY_PROVIDERS
                case "GetPlcChecksums": step = adapter.ReadPlcChecksums(request.SoftwarePath); break;
                case "GetPlcObjectFingerprints": step = adapter
                    .ReadPlcObjectFingerprints(request.SoftwarePath, request.Kind, request.Path, request.UnitName, request.UnitKind); break;
                case "ManagePlcBlockWriteProtection": step = adapter
                    .ManagePlcBlockWriteProtection(request.SoftwarePath, request.Path, request.Action, request.Password, request.NewPassword, request
                        .Confirm, dryRun, request.UnitName, request.UnitKind);
                break;
#endif
                case "ImportTechnologyObject": adapter
                    .ImportTechnologyObject(request.SoftwarePath, request.GroupPath, request.FilePath, request.Overwrite, new List<string>(), dryRun); reply
                        .Found = true; break;
                case "ImportTechnologyObjectsFromDirectory":
                    reply.Batch = adapter.ImportTechnologyObjectsFromDirectory(request.SoftwarePath, request.GroupPath, request.FilePath,
                        request.RegexName, request.Overwrite);
                    reply.OutcomeUnknown = reply.Batch.Meta?.TryGetValue("writeOutcomeUnknown", out var unknown) == true && unknown is true;
                    break;
                case "ExportTechnologyObjectsToDirectory": reply.Batch = adapter
                    .ExportTechnologyObjectsToDirectory(request.SoftwarePath, request.FilePath, request.RegexName, dryRun, request.ExpectedPlanHash); break;
                case "TraceTagCause": reply.Report = adapter.TraceTagCause(request.SoftwarePath, request.Name, request.RegexName); break;
                case "TraceTagCauseLive":
                    if (request.Action == "tagMap") reply.TagAddresses = adapter.ReadPlcTraceTagAddresses(request.SoftwarePath);
                    else reply.Report = adapter.TraceTagCause(request.SoftwarePath, request.Name, request.RegexName);
                    break;
#if PLC_WATCH_READ
                case "ExportPlcWatchTablesToDirectory": reply.Batch = adapter
                    .ExportPlcWatchTablesToDirectory(request.SoftwarePath, request.FilePath, request.RegexName,
                        request.Kind.Length == 0 ? "watch" : request.Kind, dryRun, request.ExpectedPlanHash); break;
                case "ListPlcForceTables": reply.Names = adapter.GetPlcForceTables(request.SoftwarePath)?.ToArray(); if (reply.Names == null) reply.Reason =
                    (EngineeringPlcOrganisationSession ?? new PlcSessionPort(domains)).AvailablePlcPathsSuffix(); break;
                case "SetPlcWatchTableModifyValue": step = adapter
                    .EnsureWatchTableEntry(request.SoftwarePath, request.Path, request.AddressOrValue, request.Value.Text, request.GenerateOption); break;
                case "ImportPlcWatchTableOffline": step = adapter
                    .ImportPlcWatchTableOffline(request.SoftwarePath, request.FilePath, request.GroupPath, dryRun,
                        request.Kind.Length == 0 ? "watch" : request.Kind); break;
                case "ManagePlcTableEntries": step = adapter
                    .ManagePlcTableEntries(request.SoftwarePath, request.Kind, request.Path, request.Action, request.EntryIndex, request.Confirm, dryRun,
                        request.Offset, request.Limit);
                break;
                case "GetPlcWatchTableCurrentValuesReadOnly": reply.Report = adapter
                    .ReadPlcWatchTableCurrentValuesReadOnly(request.SoftwarePath, request.Path, request.Limit); break;
                case "ProbePlcMonitorOnlineCapabilities": reply.Report = adapter.ProbePlcMonitorOnlineCapabilities(request.SoftwarePath); break;
                case "MonitorPlcWatchTableS7": reply.Report = adapter.MonitorWatchTableLiveS7(request.SoftwarePath, request.Path, request.Ip); break;
#endif
                case "GetTechnologyObjectTree": step = adapter
                    .ReadTechnologyObjectTree(request.SoftwarePath, request.GroupPath, request.IncludeParameters, request.IncludeMotionView, request
                        .MaxDepth);
                break;
                case "ManageTechnologyObject": step = adapter
                    .ManageTechnologyObject(request.SoftwarePath, request.Path, request.Action, request.TypeIdentifier, request.Version, request.Parameter,
                        request.Value, request.ValidationError, dryRun);
                break;
                case "GetMotionAxisConfiguration": step = adapter
                    .ReadMotionAxisConfiguration(request.SoftwarePath, request.Path, request.IncludeParameters, request.Offset, request.Limit); break;
                case "ManageMotionAxis": step = adapter
                    .ManageMotionAxis(request.SoftwarePath, request.Path, request.Action, request.Aspect, request.Name, request.MotionTarget, request
                        .Properties, request.TargetError, request.PropertiesError, request.SensorIndex, request.Confirm, dryRun);
                break;
                case "ExchangeMotionCamData": step = adapter
                    .ExchangeMotionCamData(request.SoftwarePath, request.Path, request.Action, request.FilePath, request.Format, request.Separator, request
                        .PointCount, dryRun);
                break;
                case "ConfigureMotionHardwareConnection": step = adapter
                    .ConfigureMotionHardwareConnection(request.SoftwarePath, request.Path, request.Aspect, request.Action, request.InputBitAddress, request
                        .OutputBitAddress, request.CopyMode, request.SensorIndex, dryRun);
                break;
                case "DeletePlcBlock": reply.Data = adapter.DeletePlcBlock(request.SoftwarePath, request.Path, dryRun, request.CrossReferences); break;
                case "DeletePlcTagTable": reply.Data = adapter.DeletePlcTagTable(request.SoftwarePath, request.Path, dryRun, request.CrossReferences);
                break;
                case "DeletePlcType": reply.Data = adapter.DeletePlcType(request.SoftwarePath, request.Path, dryRun, request.CrossReferences); break;
                case "DeleteEmptyPlcBlockGroup": step = adapter
                    .ManagePlcUserGroup(request.SoftwarePath, "blocks", request.GroupPath, "deleteEmpty", dryRun: dryRun); break;
                case "CreatePlcTypeGroup": step = adapter.ManagePlcUserGroup(request.SoftwarePath, "types", request.GroupPath, "create", dryRun: dryRun);
                break;
                case "CreatePlcBlockGroup":
                    step = adapter.ManagePlcUserGroup(request.SoftwarePath, "blocks", request.GroupPath, "create", dryRun: dryRun); break;
                case "MovePlcBlockToGroup": step = adapter
                    .MoveBlockToGroup(request.SoftwarePath, request.Name, request.GroupPath, request.AutoCreateGroup, request.FilePath, dryRun, request
                        .ExpectedPlanHash);
                break;
                case "ManagePlcUserGroup": step = adapter
                    .ManagePlcUserGroup(request.SoftwarePath, request.Family, request.GroupPath, request.Action, request.NewName, dryRun); break;
                case "ManagePlcBlockProtection": step = adapter
                    .ManagePlcBlockProtection(request.SoftwarePath, request.Path, request.Action, request.Password, request.Confirm, dryRun); break;
                case "ListPlcSystemGroups": step = adapter
                    .ReadPlcSystemGroups(request.SoftwarePath, request.UnitName, request.UnitKind, request.IncludeBlocks, request.MaxDepth); break;

                case "CreatePlcInstanceDb": step = adapter
                    .CreatePlcInstanceDb(request.SoftwarePath, request.Path, request.Name, request.GroupPath, request.AutoNumber, request.Number, dryRun);
                break;
                case "GeneratePlcSourceFromBlocks": step = adapter
                    .GeneratePlcSourceFromBlocks(request.SoftwarePath, request.Paths, request.FilePath, dryRun, request.ValidationError); break;
                case "SetPlcProgram": step = adapter.UpdatePlcProgram(request.SoftwarePath, request.Confirm, dryRun); break;
                case "GetPlcTagTableConstants": step = adapter
                    .ReadPlcTagTableConstants(request.SoftwarePath, request.Path, request.Kind, request.UnitName, request.UnitKind, request.Offset, request
                        .Limit);
                break;
                case "ManagePlcExternalSources": step = adapter
                    .ManagePlcExternalSources(request.SoftwarePath, request.Action, request.Name, request.UnitName, request.UnitKind, request.GroupPath,
                        request.FilePath, request.LibraryName, request.MasterCopyPath, request.CopyMode, request.GenerateOption, request.TargetKind, request
                        .TargetGroupPath, request.NewName, request.Confirm, dryRun);
                break;
                case "ManagePlcTagDefinition": step = adapter.ManagePlcTagDefinition(request); break;
                case "GetPlcCrossReferences":
                    reply.References = new PlcCrossReferences(EngineeringPlcOrganisationSession ?? new PlcSessionPort(domains))
                        .GetCrossReferences(request.SoftwarePath, request.Path, request.Kind, request.Filter, out var reason, out var queried, request
                            .UnitName, request.UnitKind)
                        ?.ToArray();
                    reply.Reason = reason; reply.Queried = queried; break;
                case "ImportPlcBlockVerified": step = adapter.ImportPlcBlockVerified(request, ValidatePlcVerifiedCandidate!,
                    ExecutePlcVerifiedWorkflow!, compilerEvidence);
                break;
                case "BuildAndImportPlcArtifact":
                case "RepairAndReimportPlcBlock":
                case "ImportPlcTagTablesFromDirectory":
                case "SeedProjectFromReference":
                    if (request.Action == "importBlockDirectory" && request.Operation == "SeedProjectFromReference") reply.Batch = adapter
                        .ImportBlocksFromDirectory(request.SoftwarePath, request.GroupPath, request.FilePath, request.RegexName, request.Overwrite);
                    else if (request.Action == "importBlock") reply.Found = adapter
                        .ImportBlock(request.SoftwarePath, request.GroupPath, request.FilePath, request.Overwrite, ArtifactPlan(request));
                    else if (request.Action == "importType") reply.Found = adapter
                        .ImportType(request.SoftwarePath, request.GroupPath, request.FilePath, request.Overwrite, ArtifactPlan(request));
                    else if (request.Action == "importTagTable") {
                        adapter.ImportPlcTagTable(request.SoftwarePath, request.GroupPath, request.FilePath, request.Overwrite, ArtifactPlan(request));
                        reply.Found = true; }
                    else if (request.Operation == "BuildAndImportPlcArtifact" && dryRun
                        && request.Action is "readBlockTarget" or "readTypeTarget" or "readTagTableTarget") {
                        var states = adapter.ReadArtifactTarget(request.SoftwarePath, request.GroupPath, request.Action, request.Name);
                        reply.Data = new Dictionary<string, object?> { ["TargetState"] = states, ["StateDigest"] = TargetStatePolicy.StateDigest(states) };
                        reply.Found = true; }
                    else if (request.Action == "softwarePath") reply.Message = (EngineeringPlcOrganisationSession ?? new PlcSessionPort(domains))
                        .SelectPlc(request.SoftwarePath).ExactPath;
                    else if (request.Action == "compile") {
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        reply.Compiler =
                            compilerEvidence(adapter.CompileSoftware(request.SoftwarePath, request.Password), request
                                .Operation == "RepairAndReimportPlcBlock");
                        if (request.Operation == "RepairAndReimportPlcBlock") {
                            reply.Compiler.Meta["compileElapsedMs"] = watch.ElapsedMilliseconds; reply.Compiler.Meta["softwarePath"] = request.SoftwarePath;
                            reply.Compiler.Meta["timestamp"] = TiaMcp.Logic.ModelContextProtocol.ResponseClock.Now;
                        }
                    }
                    else throw new ArgumentException("Unregistered PLC artifact action: " + request.Action);
                    break;
                case "DescribePlcBlockLogic":
                    var exported = adapter.ExportBlock(request.SoftwarePath, request.Path, request.FilePath);
                    reply.Found = exported != null;
                    if (exported != null)
                    {
                        var blockName = exported.Name;
                        var language = exported.ProgrammingLanguage.ToString();
                        reply.Data = new Dictionary<string, object?> { ["Name"] = blockName, ["ProgrammingLanguage"] = language,
                            ["Warnings"] = PlcBlockXmlPolicy.Export(ReleaseKey, language).Warnings };
                    }
                    break;
                case "CompileDevice": step = adapter.CompileDevice(request.DevicePath, request.ItemPath, compilerEvidence); break;
                case "CompileHmiDiagnostics":
                    var compileWatch = System.Diagnostics.Stopwatch.StartNew();
                    reply.Compiler = compilerEvidence(adapter.CompileSoftware(request.SoftwarePath), true);
                    reply.Compiler.Meta["compileElapsedMs"] = compileWatch.ElapsedMilliseconds; reply.Compiler.Meta["softwarePath"] = request.SoftwarePath;
                    reply.Compiler.Meta["timestamp"] = TiaMcp.Logic.ModelContextProtocol.ResponseClock.Now;
                    break;
                default: throw new ArgumentException("Unregistered PLC organisation operation: " + request.Operation);
            }
            if (step != null)
            {
                reply.Message = step.Message; reply.Meta = step.Meta;
                reply.OutcomeUnknown = step.OutcomeUnknown; reply.MayHaveChanged = step.MayHaveChanged;
            }
        }
    }
}
