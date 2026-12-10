using System.Xml.Linq;
using System;
using TiaMcp.Adapters.Native.Plc;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcpServer.Siemens;
using TiaMcp.Adapters.Contracts;
using ExportPolicy = TiaOpenness.Shared.NativeExportPolicy;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    /// <summary>
    /// PLC export, import and create operations for the selected release (the worker facade for these registry rows).
    /// Native acceptance is tracked in docs/reference/real-machine-ledger.md.
    /// The host supplies exact assembly resolution and one release-specific owner thread.
    /// </summary>
    public sealed partial class PlcExchangeOperations
    {
        private PlcMutationResult Export(string operation, string file, bool dryRun, Action<FileInfo> export, string unitName = "", bool stripVolatile = false)
        {
            var output = PlcFoundationPolicy.XmlOutput(file);
            string? recovery=null; bool normalized=false;
            if(!dryRun) recovery=PlcExportPublication.Publish(output,export,stripVolatile,value=>normalized=value);
            var mutation=Mutation(operation,dryRun);
            var result=unitName=="" ? new PlcXmlExportMutationResult() : new PlcScopedXmlExportMutationResult { UnitName=unitName };
            result.Operation=mutation.Operation; result.Executed=mutation.Executed; result.ProjectFile=mutation.ProjectFile;
            result.VolatileNormalized=normalized;
            result.OutputFile=output.FullName; result.RecoveryDirectory=recovery; return result;
        }
        public PlcMutationResult ExportBlock(string softwarePath, string blockPath, string exportPath, bool preservePath=false, bool dryRun = true) =>
            ExportBlockScoped(softwarePath, blockPath, exportPath, preservePath, dryRun);
        public PlcMutationResult ExportBlockScoped(string softwarePath, string blockPath, string exportPath, bool preservePath=false, bool dryRun = true,
                string unitName = "", bool stripVolatile = false)
        {
            var selected=ReadSelection(softwarePath);
            var path=PlcExchangePolicy.ObjectPath(blockPath,false,"blockPath");
            var blocks=BlockGroups(PlcUnitScope.Blocks(selected.Value, PlcUnitScope.Optional(selected.Value, unitName)))
                .SelectMany(g=>g.Value.Blocks.Select(b=>new Located<PlcBlock>(Child(g.Path,b.Name),b)));
            var target=PlcExchangePolicy.Exact(blocks,x=>x.Path,path,"blockPath").Value;
            TiaOpenness.Shared.NativeExportPolicy.RequireConsistent("blocks",target.IsConsistent?new string[0]:new[]{blockPath},"blockPath");
            var file=PlcExchangePolicy.ExportDestination(exportPath,path,preservePath);
            var capability=PlcBlockXmlPolicy.Export(ReleaseKey,target.ProgrammingLanguage.ToString());
            var result=Export("ExportBlock",file.FullName,dryRun,f=>{ RequireTargetOffline(selected); target.Export(f,ExportOptions.None); },unitName,
                    stripVolatile);
            capability.Apply(result); return result;
        }
        public PlcMutationResult ExportType(string softwarePath, string exportPath, string typePath, bool preservePath=false, bool dryRun = true) =>
            ExportTypeScoped(softwarePath, exportPath, typePath, preservePath, dryRun);
        public PlcMutationResult ExportTypeScoped(string softwarePath, string exportPath, string typePath, bool preservePath=false, bool dryRun = true,
                string unitName = "", bool stripVolatile = false)
        {
            var selected=ReadSelection(softwarePath);
            var path=PlcExchangePolicy.ObjectPath(typePath,false,"typePath");
            var types=TypeGroups(PlcUnitScope.Types(selected.Value, PlcUnitScope.Optional(selected.Value, unitName)))
                .SelectMany(g=>g.Value.Types.Select(t=>new Located<PlcType>(Child(g.Path,t.Name),t)));
            var target=PlcExchangePolicy.Exact(types,x=>x.Path,path,"typePath").Value;
            TiaOpenness.Shared.NativeExportPolicy.RequireConsistent("types",target.IsConsistent?new string[0]:new[]{typePath},"typePath");
            var file=PlcExchangePolicy.ExportDestination(exportPath,path,preservePath);
            return Export("ExportType", file.FullName, dryRun, f => { RequireTargetOffline(selected); target.Export(f, ExportOptions.None); },unitName,
                    stripVolatile);
        }
        public PlcMutationResult ExportTagTable(string softwarePath, string tagTableName, string exportPath, bool dryRun = true) =>
            ExportTagTableScoped(softwarePath, tagTableName, exportPath, dryRun);
        public PlcMutationResult ExportTagTableScoped(string softwarePath, string tagTableName, string exportPath, bool dryRun = true,
                string unitName = "", bool stripVolatile = false)
        {
            var tables=PlcUnitScope.TagRoot(ReadPlc(softwarePath), unitName).TagTables;
            var target=PlcExchangePolicy.Exact(tables,t=>t.Name,tagTableName,"tagTableName");
            return Export("ExportTagTable", exportPath, dryRun, f => target.Export(f, ExportOptions.None),unitName,stripVolatile);
        }
        public PlcMutationResult ImportBlocks(string softwarePath, string groupPath, string importPath, bool overwrite = false, bool dryRun = true) =>
            ImportBlocksScoped(softwarePath, groupPath, importPath, overwrite, dryRun);
        public PlcMutationResult ImportBlocksScoped(string softwarePath, string groupPath, string importPath, bool overwrite = false, bool dryRun = true,
                string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null, string expectedPlanHash = "")
        {
            PlcNativeImportOptions.Validate(ReleaseKey, "block", swImportOptions, importOptions, unitName);
            var selected=ReadSelection(softwarePath);
            var input = PlcFoundationPolicy.XmlInput(importPath);
            var targetUnit = PlcUnitScope.Optional(selected.Value, unitName);
            var destination = PlcExchangePolicy
                .Exact(BlockGroups(PlcUnitScope.Blocks(selected.Value, targetUnit)), x => x.Path, PlcExchangePolicy
                    .ObjectPath(groupPath,true,"groupPath"),"groupPath");
            var target = destination.Value;
            IEnumerable<PlcBlock> Replacements(XDocument document) =>
                TargetStatePolicy.Replaced(target.Blocks, b => b.Name, ImportNames(document));
            string? newBlock = null;
            void Precheck(XDocument document)
            {
                RequireScopedImportAvailable(document, "SW.Blocks.", overwrite, selected.Value, unitName, targetUnit,
                    (unit, name) => BlockGroups(PlcUnitScope.Blocks(selected.Value, unit))
                        .Any(g => PlcFoundationPolicy.SymbolExists(g.Value.Blocks, n => g.Value.Blocks.Find(n), b => b.Name, name)));
                newBlock = SingleNewImportName(document, overwrite, "SW.Blocks.FC", "SW.Blocks.FB", "SW.Blocks.OB",
                    "SW.Blocks.GlobalDB", "SW.Blocks.InstanceDB");
            }
            return ImportXml("ImportBlocks",input,dryRun, selected.ExactPath, destination.Path, overwrite, expectedPlanHash,
                    document => Replacements(document).Select(b => ImportTarget(groupPath, destination.Path, b.GetType().Name, b.Name,
                        name => PlcImportTargetState.Read(b, destination.Path, name),
                        file => WithTargetOffline(selected, () => { b.Export(file, ExportOptions.WithDefaults); return true; }),
                        () => ExportPolicy.BlockRecoveryBlocker(ReleaseKey,
                            () => PlcBlockXmlPolicy.Export(ReleaseKey, b.ProgrammingLanguage.ToString()).FullProgramRestoreSupported == false,
                            () => b.IsConsistent, () => b.IsKnowHowProtected))),
                    ()=>
                    WithTargetOffline(selected,()=>ImportBlocksWithReadback(target.Blocks, input,
                        PlcNativeImportOptions.General(overwrite, importOptions), swImportOptions, newBlock).Select(b=>b.Name)),
                    ()=>PlcBlockXmlPolicy.Import(ReleaseKey,input.FullName), Precheck, unitName: unitName,
                    swImportOptions: swImportOptions, importOptions: importOptions);
        }
        private static IList<PlcBlock> ImportBlocksWithReadback(PlcBlockComposition blocks, FileInfo file, ImportOptions options,
            string[]? softwareOptions, string? newBlock, Action? dispatch = null)
            => ImportWithReadback(() => PlcNativeImportOptions.Blocks(blocks, file, options, softwareOptions, dispatch), newBlock,
                options == ImportOptions.None && (softwareOptions == null || softwareOptions.Length == 0),
                name => PlcFoundationPolicy.SymbolExists(blocks, n => blocks.Find(n), b => b.Name, name));

        private static IList<PlcType> ImportTypesWithReadback(PlcTypeComposition types, FileInfo file, ImportOptions options,
            string[]? softwareOptions, string? newType)
            => ImportWithReadback(() => PlcNativeImportOptions.Types(types, file, options, softwareOptions), newType,
                options == ImportOptions.None && (softwareOptions == null || softwareOptions.Length == 0),
                name => PlcFoundationPolicy.SymbolExists(types, n => types.Find(n), t => t.Name, name));
        public PlcMutationResult ImportTypes(string softwarePath, string groupPath, string importPath, bool overwrite = false, bool dryRun = true) =>
            ImportTypesScoped(softwarePath, groupPath, importPath, overwrite, dryRun);
        public PlcMutationResult ImportTypesScoped(string softwarePath, string groupPath, string importPath, bool overwrite = false, bool dryRun = true,
                string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null, string expectedPlanHash = "")
        {
            PlcNativeImportOptions.Validate(ReleaseKey, "UDT", swImportOptions, importOptions, unitName);
            var selected=ReadSelection(softwarePath);
            var input = PlcFoundationPolicy.XmlInput(importPath);
            var targetUnit = PlcUnitScope.Optional(selected.Value, unitName);
            var destination = PlcExchangePolicy
                .Exact(TypeGroups(PlcUnitScope.Types(selected.Value, targetUnit)), x => x.Path, PlcExchangePolicy
                    .ObjectPath(groupPath,true,"groupPath"),"groupPath");
            var target = destination.Value;
            IEnumerable<PlcType> Replacements(XDocument document) =>
                TargetStatePolicy.Replaced(target.Types, t => t.Name, ImportNames(document));
            string? newType = null;
            void Precheck(XDocument document)
            {
                RequireScopedImportAvailable(document, "SW.Types.", overwrite, selected.Value, unitName, targetUnit,
                    (unit, name) => TypeGroups(PlcUnitScope.Types(selected.Value, unit))
                        .Any(g => PlcFoundationPolicy.SymbolExists(g.Value.Types, n => g.Value.Types.Find(n), t => t.Name, name)));
                newType = SingleNewImportName(document, overwrite, "SW.Types.PlcStruct");
            }
            return ImportXml("ImportTypes",input,dryRun, selected.ExactPath, destination.Path, overwrite, expectedPlanHash,
                    document => Replacements(document).Select(t => ImportTarget(groupPath, destination.Path, "UDT", t.Name,
                        name => PlcImportTargetState.Read(t, destination.Path, name),
                        file => WithTargetOffline(selected, () => { t.Export(file, ExportOptions.WithDefaults); return true; }),
                        () => ExportPolicy.ExportBlocker(t.IsConsistent))),
                    ()=>
                    WithTargetOffline(selected,()=>ImportTypesWithReadback(target.Types, input,
                        PlcNativeImportOptions.General(overwrite, importOptions), swImportOptions, newType).Select(t=>t.Name)),
                    precheck: Precheck, unitName: unitName, swImportOptions: swImportOptions, importOptions: importOptions);
        }
        public PlcMutationResult ImportTagTables(string softwarePath, string folderPath, string importPath, bool overwrite = false, bool dryRun = true) =>
            ImportTagTablesScoped(softwarePath, folderPath, importPath, overwrite, dryRun);
        public PlcMutationResult ImportTagTablesScoped(string softwarePath, string folderPath, string importPath, bool overwrite = false, bool dryRun = true,
                string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null, string expectedPlanHash = "")
        {
            PlcNativeImportOptions.Validate(ReleaseKey, "TagTable", swImportOptions, importOptions, unitName);
            var input = PlcFoundationPolicy.XmlInput(importPath);
            var selected = ReadSelection(softwarePath);
            var destination = PlcExchangePolicy.Exact(TagGroups(PlcUnitScope.TagRoot(selected.Value, unitName)), x => x.Path,
                PlcExchangePolicy.ObjectPath(folderPath,true,"folderPath"),"folderPath");
            var target = destination.Value;
            IEnumerable<PlcTagTable> Replacements(XDocument document) =>
                TargetStatePolicy.Replaced(target.TagTables, t => t.Name, ImportNames(document));
            string? newTable = null;
            void Precheck(XDocument document)
            {
                PlcFoundationPolicy.RequireImportAvailable(document, "SW.Tags.PlcTagTable", overwrite,
                    name => TagGroups(PlcUnitScope.TagRoot(ReadPlc(softwarePath), unitName))
                        .Any(g => PlcFoundationPolicy.SymbolExists(g.Value.TagTables, n => g.Value.TagTables.Find(n), t => t.Name, name)));
                newTable = SingleNewImportName(document, overwrite, "SW.Tags.PlcTagTable");
            }
            return ImportXml("ImportTagTables", input, dryRun, selected.ExactPath, destination.Path, overwrite, expectedPlanHash,
                document => Replacements(document).Select(t => ImportTarget(folderPath, destination.Path, "TagTable", t.Name,
                    name => PlcImportTargetState.Read(t, destination.Path, name),
                    file => t.Export(file, ExportOptions.WithDefaults))),
                () => PlcTagWrites.Import(target.TagTables, input, PlcNativeImportOptions.General(overwrite, importOptions), newTable, null)
                    .Select(t => t.Name),
                precheck: Precheck, unitName: unitName, swImportOptions: swImportOptions, importOptions: importOptions);
        }
        private static (ExportPolicy.RecoveryTarget Backup, Func<TargetState> Read, Func<string, TargetState> Blocked) ImportTarget(
            string backupGroup, string exactGroup, string kind, string name, Func<string, TargetState> read, Action<FileInfo> export,
            Func<string>? blocker = null) =>
            (new ExportPolicy.RecoveryTarget { Object = backupGroup + "/" + name, Export = export, InspectBlocker = blocker },
                () => read(name), reason => TargetState.Blocked(kind, name, exactGroup, reason));
        private static string[] ImportNames(System.Xml.Linq.XDocument document) => document.Root!.Elements()
            .Where(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal))
            .SelectMany(e => e.Elements().Where(a => a.Name.LocalName == "AttributeList"))
            .SelectMany(a => a.Elements().Where(n => n.Name.LocalName == "Name"))
            .Select(e => e.Value).ToArray();
        private PlcMutationResult ImportXml(string operation,FileInfo input,bool dryRun, string software, string group, bool overwrite, string expectedPlanHash,
                Func<XDocument, IEnumerable<(ExportPolicy.RecoveryTarget Backup, Func<TargetState> Read, Func<string, TargetState> Blocked)>> targets,
                Func<IEnumerable<string>> import,
                Func<PlcBlockXmlCapability>? format=null, Action<XDocument>? precheck=null, string unitName="",
                string[]? swImportOptions=null, string[]? importOptions=null)
        {
            using(var stream=TiaOpenness.Shared.NativeInputPolicy.OpenRead(input.FullName,"importPath"))
            using(var sha=System.Security.Cryptography.SHA256.Create())
            {
                // Keep the file read-locked from validation/hash through native import.
                PlcFoundationPolicy.XmlInput(input.FullName, out var document);
                precheck?.Invoke(document);
                var hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                TiaOpenness.Shared.NativeExportPolicy.RecoveryEvidence? recovery = null;
                try
                {
                    var capability=format?.Invoke();
                    if(!dryRun) capability?.RequireImport();
                    TargetState[] ReadStates(ExportPolicy.RecoveryEvidence? inspection = null) =>
                        overwrite ? ExportPolicy.ReadImportStates(targets(document), inspection) : Array.Empty<TargetState>();
                    if (dryRun && overwrite) recovery = new ExportPolicy.RecoveryEvidence();
                    var admitted = dryRun || expectedPlanHash.Length != 0 ? ReadStates(recovery) : null;
                    string? planHash = admitted == null ? null : TargetStatePolicy.PlanHash(ReleaseKey, lifecycle.ProjectFile!, operation, software,
                        unitName, group, overwrite, swImportOptions, importOptions, hash, admitted);
                    if (!dryRun && admitted != null && TargetStatePolicy.Mismatch(expectedPlanHash, planHash!) is string reason)
                        throw TargetStatePolicy.Stale(reason);
                    if(!dryRun && overwrite)
                    {
                        try
                        {
                            recovery = ExportPolicy.SingleImportRecovery(targets(document).Select(target => target.Backup),
                                PlcBatchImportRecovery.Directory, TiaMcp.Core.Protocol.Locations.DataLocations.Current.RecoveryAttemptedPath);
                        }
                        catch (Exception error) when (error is not AdapterPreconditionException { ParamName: "groupPath" or "softwarePath" })
                        {
                            throw AdapterPreconditionException.Failed("Overwrite refused because recovery preparation failed (" + error.GetType().Name + ").",
                                "backup-unavailable", "overwrite");
                        }
                        recovery.RequireExportableBackups();
                    }
                    if (!dryRun && overwrite && admitted != null) TargetStatePolicy.RequireSame(admitted, ReadStates());
                    var result=Mutation(operation,dryRun,dryRun ? null : import(),scoped:true);
                    capability?.Apply(result);
                    var scope=(PlcScopedMutationResult)result;
                    scope.PlanHash = planHash;
                    scope.TargetState = admitted;
                    scope.UnitName=unitName; scope.SwImportOptions=swImportOptions ?? Array.Empty<string>(); scope.ImportOptions=importOptions ?? Array
                        .Empty<string>();
                    result.InputFile=input.FullName; result.InputSha256=hash;
                    if (recovery != null)
                    {
                        result.RecoveryDirectory = recovery.Directory; result.RecoveryFiles = recovery.Files;
                        result.RecoveryWarning = recovery.Warning; result.RecoverySkipped = recovery.Skipped.ToArray();
                    }
                    result.RecoveryStatus = dryRun && overwrite ? "not-attempted-preview" : recovery?.Status ?? "not-needed";
                    if (operation == "ImportBlocks" && overwrite)
                        result.Warnings = result.Warnings
                            .Concat(new[] {
                                "XML overwrite can detach a block from its library type. Review library instances and their callers before execution; the " +
                                    "XML backup does not restore a library type link. Use the library type workflow when the link must be preserved."
                            })
                            .ToArray();
                    if (dryRun && overwrite)
                        result.Warnings = result.Warnings
                            .Concat(new[] {
                                "Preview does not export recovery files. Apply warns for API-limited targets and refuses if an available backup fails."
                            })
                            .ToArray();
                    return result;
                }
                catch(Exception ex)
                {
                    ex.Data["inputFile"]=input.FullName; ex.Data["inputSha256"]=hash;
                    if (recovery?.Directory != null) ex.Data["recoveryDirectory"] = recovery.Directory;
                    if (!ex.Data.Contains("recoveryFiles")) ex.Data["recoveryFiles"] = recovery?.Files ?? new Dictionary<string, string>();
                    if (recovery?.Warning != null)
                    {
                        ex.Data["recoveryStatus"] = recovery.Status;
                        ex.Data["recoveryWarning"] = recovery.Warning;
                        ex.Data["recoverySkipped"] = recovery.Skipped.ToArray();
                        ex.Data["attemptedPath"] = TiaMcp.Core.Protocol.Locations.DataLocations.Current.RecoveryAttemptedPath;
                    }
                    throw;
                }
            }
        }
        public PlcMutationResult CreateTagTable(string plc, string group, string name, bool dryRun = true)
        {
            PlcFoundationPolicy.RequireName(name);
            var target = PlcFoundationPolicy.Exact(TagGroups(Plc(plc).TagTableGroup), x => x.Path,
                ObjectPathEncoding.NormalizePath(group,"group"),"group").Value;
            if (target.TagTables.Find(name) != null) throw new AdapterPreconditionException("Tag table already exists.","name");
            if (!dryRun) PlcTagWrites.CreateTable(target, name);
            return Mutation("CreateTagTable", dryRun, new[] { name });
        }
        public PlcMutationResult CreateTag(string plc, string table, string name, string dataType, string address, bool dryRun = true)
        {
            PlcFoundationPolicy.RequireName(name);
            if (string.IsNullOrWhiteSpace(dataType) || string.IsNullOrWhiteSpace(address))
                throw new AdapterPreconditionException("Data type and logical address are required.",string.IsNullOrWhiteSpace(dataType) ? "dataType"
                    : "address");
            var target = Table(plc, table);
            if (target.Tags.Find(name) != null) throw new AdapterPreconditionException("Tag already exists.","name");
            RequireUniqueSymbol(plc, name);
            if (!dryRun) PlcTagWrites.CreateTag(target, name, dataType, address);
            return Mutation("CreateTag", dryRun, new[] { name });
        }
        public PlcMutationResult CreateUserConstant(string plc, string table, string name, string dataType, string value, bool dryRun = true)
        {
            PlcFoundationPolicy.RequireName(name);
            if (string.IsNullOrWhiteSpace(dataType) || string.IsNullOrWhiteSpace(value))
                throw new AdapterPreconditionException("Data type and value are required.",string.IsNullOrWhiteSpace(dataType) ? "dataType" : "value");
            var target = Table(plc, table);
            if (target.UserConstants.Find(name) != null) throw new AdapterPreconditionException("User constant already exists.","name");
            RequireUniqueSymbol(plc, name);
            if (!dryRun) PlcTagWrites.CreateConstant(target, name, dataType, value);
            return Mutation("CreateUserConstant", dryRun, new[] { name });
        }
        // Tags and constants share one symbol namespace per PLC: TIA refuses a duplicate in any table only inside the
        // native Create (seen on the V14 SP1 VM as an unknown outcome). Look up each composition before Create.
        private void RequireUniqueSymbol(string plc, string name)
        {
            // Finish cheap exact lookups across all tables before any case probe or symbol enumeration.
            var table = PlcFoundationPolicy.SymbolOwner(Tables(plc).Select(t => t.Value),
                t => t.Tags.Find(name) != null || t.UserConstants.Find(name) != null || t.SystemConstants.Find(name) != null,
                t => PlcFoundationPolicy.SymbolExists(t.Tags, selectedName => t.Tags.Find(selectedName), tag => tag.Name, name, true)
                    || PlcFoundationPolicy.SymbolExists(t.UserConstants, selectedName => t.UserConstants.Find(selectedName), c => c.Name, name, true)
                    || PlcFoundationPolicy.SymbolExists(t.SystemConstants, selectedName => t.SystemConstants.Find(selectedName), c => c.Name, name, true));
            if (table != null)
                throw new AdapterPreconditionException("A tag or constant with this name already exists in tag table '" + table.Name
                    + "'; PLC symbol names are unique per PLC.", "name");
        }
    }
}
