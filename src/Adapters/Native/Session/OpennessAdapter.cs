using System;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters;
using TiaMcpServer.Siemens;

namespace TiaMcp.Adapters
{
    // Borrows an already validated engine. No native access, thread switch or ownership transfer.
    public sealed class OpennessAdapter : IOpennessAdapter
    {
        private readonly PlcFoundationEngine engine;
        public OpennessAdapter(PlcFoundationEngine engine)
        {
            this.engine=engine ?? throw new ArgumentNullException(nameof(engine));
            PortalSession=new SessionFacet(engine);
            PlcProgram=new ProgramFacet(engine);
            PlcData=new DataFacet(engine);
        }
        public string ReleaseKey => engine.ReleaseKey;
        public string ApiIdentity => OpennessReleaseContract.For(ReleaseKey).CoreAssemblyIdentity.FullName;
        public AdapterCapabilities Capabilities => AdapterCapabilities.PortalSession | AdapterCapabilities.PlcProgram | AdapterCapabilities.PlcData
#if PLC_SOURCE_RESULTS
            | AdapterCapabilities.SourceGenerationResults
#endif
#if PLC_RH
            | AdapterCapabilities.RedundantPlc
#endif
#if PLC_WATCH_READ
            | AdapterCapabilities.WatchTableRead
#endif
#if PLC_SPECIAL_EXPORT
            | AdapterCapabilities.TechnologyObjectExport
#if PLC_WATCH_READ
            | AdapterCapabilities.WatchTableExport
#endif
#endif
#if PLC_WATCH_EXPORT
            | AdapterCapabilities.WatchTableExport
#endif
#if PLC_SAFETY
            | AdapterCapabilities.Safety
#endif
#if PLC_TECH_GROUP_READ
            | AdapterCapabilities.TechnologyObjectGroups
#endif
#if PLC_HARDWARE_CATALOG
            | AdapterCapabilities.HardwareCatalog
#endif
#if PLC_DOCUMENT_EXPORT
            | AdapterCapabilities.PlcDocuments
#endif
            ;
        public IPortalSession PortalSession { get; }
        public IPlcProgram PlcProgram { get; }
        public IPlcData PlcData { get; }
        public IHardware? Hardware => null;
        public IVersionControl? VersionControl => null;
        public IHmiExport? HmiExport => null;
        public IStudioSession? StudioSession => null;

        private sealed class SessionFacet : IPortalSession
        {
            private readonly PlcFoundationEngine engine;
            internal SessionFacet(PlcFoundationEngine engine) { this.engine=engine; }
            public PlcConnectionResult Attach(int processId) => engine.Attach(processId);
            public PlcProjectDetails[] ListProjects() => engine.ListProjects();
            public void RequireProjectIdentity(string expectedProjectFile) => engine.RequireProjectIdentity(expectedProjectFile);
            public PlcMutationResult BindProject(string projectName,string expectedProjectFile) => engine.BindProject(projectName, expectedProjectFile);
            public PlcMutationResult OpenProject(string path, bool dryRun = true) => engine.OpenProject(path, dryRun);
            public PlcMutationResult CreateProject(string directoryPath, string projectName, bool dryRun = true) => engine
                .CreateProject(directoryPath, projectName, dryRun);
            public PlcMutationResult SaveProject(bool dryRun = true) => engine.SaveProject(dryRun);
            public PlcMutationResult CloseProject(bool dryRun = true) => engine.CloseProject(dryRun);
            public void UnbindProject() => engine.UnbindProject();
            public string ReadProjectTree() => engine.PlcRead.ReadProjectTree();
            public PlcRuntimeState ReadState() => engine.ReadState();
            public PlcProcessQuery ReadPortalProcessProjects() => engine.ReadPortalProcessProjects();
            public PlcConnectReadiness ReadPortalConnectReadiness(int processId) => engine.ReadPortalConnectReadiness(processId);
            public PlcDisconnectResult Disconnect() => engine.Disconnect();
        }

        private sealed class ProgramFacet : IPlcProgram
        {
            private readonly PlcFoundationEngine engine;
            internal ProgramFacet(PlcFoundationEngine engine) { this.engine=engine; }
            public PlcCompileResult CompileSoftware(string softwarePath, string password="", bool dryRun = true,
                string scope = "software", string scopePath = "", string unitName = "") => engine.PlcOrganisation
                .CompileSoftwareScoped(softwarePath, password, dryRun, scope, scopePath, unitName);
            public PlcExternalSourceDeleteResult DeletePlcExternalSource(string softwarePath,string groupPath,string externalSourceName,bool dryRun=true,
                    string expectedPlanHash="",bool confirm=false,string expectedProjectFile="") =>
                engine.PlcExchange.DeletePlcExternalSource(softwarePath, groupPath, externalSourceName, dryRun, expectedPlanHash, confirm, expectedProjectFile);
            public PlcDocumentExportResult ExportAsDocuments(string softwarePath,string blockPath,string exportPath,bool preservePath=false,
                    string expectedPlanHash="",bool dryRun=true) =>
                engine.PlcExchange.ExportAsDocuments(softwarePath, blockPath, exportPath, preservePath, expectedPlanHash, dryRun);
            public PlcMutationResult ExportBlock(string softwarePath, string blockPath, string exportPath, bool preservePath=false, bool dryRun = true,
                    string unitName = "", bool stripVolatile = false) =>
                engine.PlcExchange.ExportBlockScoped(softwarePath, blockPath, exportPath, preservePath, dryRun, unitName, stripVolatile);
            public PlcBatchExportResult ExportBlocks(string softwarePath,string groupPath,string exportPath,bool recursive=false,int maxItems=128,
                    string expectedInventoryHash="",bool dryRun=true, string unitName = "", bool stripVolatile = false) =>
                engine.PlcExchange.ExportBlocks(softwarePath, groupPath, exportPath, recursive, maxItems, expectedInventoryHash, dryRun, unitName,
                    stripVolatile);
            public PlcBatchDocumentExportResult ExportBlocksAsDocuments(string softwarePath,string groupPath,string exportPath,bool recursive=false,
                    int maxItems=128,bool preservePath=false,string expectedPlanHash="",bool dryRun=true) =>
                engine.PlcExchange.ExportBlocksAsDocuments(softwarePath, groupPath, exportPath, recursive, maxItems, preservePath, expectedPlanHash, dryRun);
            public PlcSpecialExportResult ExportPlcWatchTable(string softwarePath,string watchTableName,string exportPath,string expectedPlanHash="",
                    bool dryRun=true) =>
                engine.PlcExchange.ExportPlcWatchTable(softwarePath, watchTableName, exportPath, expectedPlanHash, dryRun);
            public PlcSpecialExportResult ExportTechnologyObject(string softwarePath,string toName,string exportPath,string expectedPlanHash="",bool dryRun=
                    true) =>
                engine.PlcExchange.ExportTechnologyObject(softwarePath, toName, exportPath, expectedPlanHash, dryRun);
            public PlcExternalSourceGenerationResult GenerateBlocksFromExternalSource(string softwarePath,string externalSourceName,bool dryRun=true,
                    string expectedPlanHash="",bool confirm=false,string expectedProjectFile="") =>
                engine.PlcExchange.GenerateBlocksFromExternalSource(softwarePath, externalSourceName, dryRun, expectedPlanHash, confirm, expectedProjectFile);
            public PlcMutationResult ImportBlocks(string softwarePath, string groupPath, string importPath, bool overwrite = false, bool dryRun = true,
                    string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null, string expectedPlanHash = "") =>
                engine.PlcExchange.ImportBlocksScoped(softwarePath, groupPath, importPath, overwrite, dryRun, unitName, swImportOptions,
                    importOptions, expectedPlanHash);
            public PlcBatchImportResult ImportBlocksFromDirectory(string softwarePath,string groupPath,string dir,string regexName="",bool overwrite=false,
                    bool dryRun=true,string[]? importOrder=null,string expectedPlanHash="",bool confirm=false,string expectedProjectFile="",int maxItems=128,
                    string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null) =>
                engine.PlcExchange
                .ImportBlocksFromDirectory(softwarePath, groupPath, dir, regexName, overwrite, dryRun, importOrder, expectedPlanHash, confirm,
                    expectedProjectFile, maxItems, unitName, swImportOptions, importOptions);
            public PlcBatchDocumentImportResult ImportBlocksFromDocuments(string softwarePath,string groupPath,string importPath,
                    string[] fileNamesWithoutExtension,bool overwrite=false,bool dryRun=true,string expectedPlanHash="",bool confirm=false,
                    string expectedProjectFile="") =>
                engine.PlcExchange
                .ImportBlocksFromDocuments(softwarePath, groupPath, importPath, fileNamesWithoutExtension, overwrite, dryRun, expectedPlanHash, confirm,
                    expectedProjectFile);
            public PlcDocumentImportResult ImportFromDocuments(string softwarePath,string groupPath,string importPath,string fileNameWithoutExtension,
                    bool overwrite=false,bool dryRun=true,string expectedPlanHash="",bool confirm=false,string expectedProjectFile="") =>
                engine.PlcExchange
                .ImportFromDocuments(softwarePath, groupPath, importPath, fileNameWithoutExtension, overwrite, dryRun, expectedPlanHash, confirm,
                    expectedProjectFile);
            public PlcExternalSourceImportResult ImportPlcExternalSource(string softwarePath,string groupPath,string filePath,bool dryRun=true,
                    string expectedPlanHash="",bool confirm=false,string expectedProjectFile="") =>
                engine.PlcExchange.ImportPlcExternalSource(softwarePath, groupPath, filePath, dryRun, expectedPlanHash, confirm, expectedProjectFile);
            public PlcBatchImportResult ImportPlcProgramFromDirectory(string softwarePath,string sourceDir,string typeGroupPath="",string tagFolderPath="",
                    string technologyFolderPath="",string blockGroupPath="",string regexName="",bool compileAfter=false,bool stopOnImportFailure=true,
                    bool dryRun=true,string[]? importOrder=null,string expectedPlanHash="",bool confirm=false,string expectedProjectFile="",bool overwrite=
                    false,int maxItems=128, string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null) =>
                engine.PlcExchange
                .ImportPlcProgramFromDirectory(softwarePath, sourceDir, typeGroupPath, tagFolderPath, technologyFolderPath, blockGroupPath, regexName,
                    compileAfter, stopOnImportFailure, dryRun, importOrder, expectedPlanHash, confirm, expectedProjectFile, overwrite, maxItems, unitName,
                    swImportOptions, importOptions);
            public PlcObjectInfo[] ListBlocks(string plc) => engine.PlcRead.ListBlocks(plc);
            public PlcObjectInfo[] ListPlcs() => engine.PlcRead.ListPlcs();
            public PlcExternalSourceImportPlan PlanPlcExternalSourceImport(string softwarePath,string groupPath,string filePath,string allowedFilePath,
                    bool dryRun=true,string expectedPlanHash="",bool confirm=false,string expectedProjectFile="") =>
                engine.PlcExchange.PlanPlcExternalSourceImport(softwarePath, groupPath, filePath, allowedFilePath, dryRun, expectedPlanHash, confirm,
                    expectedProjectFile);
            public PlcBlockHierarchy ReadBlockHierarchy(string softwarePath) => engine.PlcRead.ReadBlockHierarchy(softwarePath);
            public PlcBlockDetails ReadBlockInfo(string softwarePath, string blockPath) => engine.PlcRead.ReadBlockInfo(softwarePath, blockPath);
            public PlcBlockDetails[] ReadBlocks(string softwarePath, string regexName = "") => engine.PlcRead.ReadBlocks(softwarePath, regexName);
            public string[] ReadExternalSourceNames(string softwarePath) => engine.PlcRead.ReadExternalSourceNames(softwarePath);
            public PlcSoftwareDetails ReadSoftwareInfo(string softwarePath) => engine.PlcRead.ReadSoftwareInfo(softwarePath);
            public PlcSoftwareTreeDetails ReadSoftwareTree(string softwarePath) => engine.PlcRead.ReadSoftwareTree(softwarePath);
            public PlcSupplementaryReadResult ReadTechnologyObjects(string softwarePath) => engine.PlcRead.ReadTechnologyObjects(softwarePath);
            public PlcSupplementaryReadResult ReadWatchTableNames(string softwarePath) => engine.PlcRead.ReadWatchTableNames(softwarePath);
        }

        private sealed class DataFacet : IPlcData
        {
            private readonly PlcFoundationEngine engine;
            internal DataFacet(PlcFoundationEngine engine) { this.engine=engine; }
            public PlcObjectInfo[] ListTypes(string plc) => engine.PlcRead.ListTypes(plc);
            public PlcObjectInfo[] ListTagTables(string plc) => engine.PlcRead.ListTagTables(plc);
            public PlcObjectInfo[] ListTags(string plc, string table, string unitName = "", bool includeUnits = false) => engine.PlcRead
                .ListTagsScoped(plc, table, unitName, includeUnits);
            public PlcObjectInfo[] ListUserConstants(string plc, string table, string unitName = "", bool includeUnits = false) => engine.PlcRead
                .ListUserConstantsScoped(plc, table, unitName, includeUnits);
            public PlcObjectInfo[] ListSystemConstants(string plc, string table, string unitName = "", bool includeUnits = false) => engine.PlcRead
                .ListSystemConstantsScoped(plc, table, unitName, includeUnits);
            public PlcTypeDetails ReadTypeInfo(string softwarePath, string typePath) => engine.PlcRead.ReadTypeInfo(softwarePath, typePath);
            public PlcTypeDetails[] ReadTypes(string softwarePath, string regexName = "") => engine.PlcRead.ReadTypes(softwarePath, regexName);
            public string[] ReadTagTableNames(string softwarePath) => engine.PlcRead.ReadTagTableNames(softwarePath);
            public PlcMutationResult ExportType(string softwarePath, string exportPath, string typePath, bool preservePath=false, bool dryRun = true,
                    string unitName = "", bool stripVolatile = false) =>
                engine.PlcExchange.ExportTypeScoped(softwarePath, exportPath, typePath, preservePath, dryRun, unitName, stripVolatile);
            public PlcBatchExportResult ExportTypes(string softwarePath,string groupPath,string exportPath,bool recursive=false,int maxItems=128,
                    string expectedInventoryHash="",bool dryRun=true, string unitName = "", bool stripVolatile = false) =>
                engine.PlcExchange.ExportTypes(softwarePath, groupPath, exportPath, recursive, maxItems, expectedInventoryHash, dryRun, unitName,
                    stripVolatile);
            public PlcMutationResult ExportTagTable(string softwarePath, string tagTableName, string exportPath, bool dryRun = true,
                    string unitName = "", bool stripVolatile = false) =>
                engine.PlcExchange.ExportTagTableScoped(softwarePath, tagTableName, exportPath, dryRun, unitName, stripVolatile);
            public PlcBatchExportResult ExportTagTables(string softwarePath,string groupPath,string exportPath,bool recursive=false,int maxItems=128,
                    string expectedInventoryHash="",bool dryRun=true, string unitName = "", bool stripVolatile = false) =>
                engine.PlcExchange.ExportTagTables(softwarePath, groupPath, exportPath, recursive, maxItems, expectedInventoryHash, dryRun, unitName,
                    stripVolatile);
            public PlcMutationResult ImportTypes(string softwarePath, string groupPath, string importPath, bool overwrite = false, bool dryRun = true,
                    string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null, string expectedPlanHash = "") =>
                engine.PlcExchange.ImportTypesScoped(softwarePath, groupPath, importPath, overwrite, dryRun, unitName, swImportOptions,
                    importOptions, expectedPlanHash);
            public PlcMutationResult ImportTagTables(string softwarePath, string folderPath, string importPath, bool overwrite = false, bool dryRun = true,
                    string unitName = "", string[]? swImportOptions = null, string[]? importOptions = null, string expectedPlanHash = "") =>
                engine.PlcExchange.ImportTagTablesScoped(softwarePath, folderPath, importPath, overwrite, dryRun, unitName,
                    swImportOptions, importOptions, expectedPlanHash);
            public PlcMutationResult CreateTagTable(string plc, string group, string name, bool dryRun = true) => engine.PlcExchange
                .CreateTagTable(plc, group, name, dryRun);
            public PlcMutationResult CreateTag(string plc, string table, string name, string dataType, string address, bool dryRun = true) => engine.PlcExchange
                .CreateTag(plc, table, name, dataType, address, dryRun);
            public PlcMutationResult CreateUserConstant(string plc, string table, string name, string dataType, string value, bool dryRun = true) =>
                engine.PlcExchange
                .CreateUserConstant(plc, table, name, dataType, value, dryRun);
        }
    }
}
