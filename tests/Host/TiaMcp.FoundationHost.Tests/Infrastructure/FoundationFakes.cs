using System.Reflection;
using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using static TiaMcp.FoundationHost.Tests.FamilyReplyShapes;
using TiaMcp.FoundationHost;

public class ServerProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => null;
}
internal sealed class FakeWorker : IFoundationWorker
{
    internal int Calls;
    internal string? Operation;
    internal JsonObject? Arguments;
    internal CancellationToken Token;
    internal bool ValidateReplies { get; init; } = true;
    public Task<JsonNode?> Call(string operation, JsonObject arguments, CancellationToken token)
    {
        Calls++;
        Operation = operation;
        Arguments = arguments;
        Token = token;

        bool execute = !((bool?)arguments["dryRun"] ?? operation != "BindProject");
        string project = (string?)arguments["expectedProjectFile"] is { Length: > 0 } requested ? requested : @"C:\Projects\Example.ap17";
        string PathArgument(string name) => ObjectPathEncoding.NormalizePath((string)arguments[name]!);

        // ReadProjectTree returns text. ListProjects, ListTags, ListUserConstants and ListSystemConstants return arrays.
        // The remaining Read* operations (ReadBlocks, ReadTypes, ReadTagTableNames and ReadExternalSourceNames) also return arrays.
        JsonNode? reply = operation switch {
            "ExportBlocksAsDocuments" => BatchDocumentExportTests.Payload(arguments),
            "ImportBlocksFromDocuments" => BatchDocumentImportTests.Payload(arguments),
            "ImportFromDocuments" => DocumentImportTests.Payload(arguments, execute),
            "ExportAsDocuments" => DocumentExportTests.Payload(arguments),
            "AddDeviceWithFallback" => DeviceAddDispatchTests.Payload(arguments),
            "SearchHardwareCatalog" => Serialize(PlcHardwareCatalogPolicy.Search("19", (string)arguments["keyword"]!,
                (int)arguments["limit"]!, _ => [], (int?)arguments["offset"] ?? 0)),
            "DeletePlcExternalSource" => ExternalSourceDeleteTests.Payload(arguments),
            "PlanPlcExternalSourceImport" => ExternalSourcePlanTests.Payload(arguments),
            "ImportPlcExternalSource" or "GenerateBlocksFromExternalSource" => ExternalSourceWorkflowTests.Payload(operation, arguments),
            "ReadState" or "ReadPortalProcessProjects" or "ReadPortalConnectReadiness" => RuntimeQueryTests.Payload(operation, (int?)arguments["processId"]),
            "ReadWatchTableNames" or "ReadTechnologyObjects" => Serialize(new PlcSupplementaryReadResult {
                SoftwarePath = "devices/D/CPU", ReleaseKey = "20",
                Scope = operation == "ReadWatchTableNames" ? SupplementaryReadContract.WatchScope : SupplementaryReadContract.TechnologyScope
            }),
            "ReadSoftwareInfo" => Serialize(new PlcSoftwareDetails { Name = "PLC", Meta = new { softwarePath = "devices/D/CPU", scope = "ordinary PLC" } }),
            "ReadSoftwareTree" => Serialize(new PlcSoftwareTreeDetails { Tree = "PLC [PLC Software]", Meta = new {
                softwarePath = "devices/D/CPU", scope = "ordinary PLC", paths = new[] {
                    new { name = "Program blocks", path = "devices/D/CPU/blocks", kind = "block-group", objectPath = "", selectorParameter = "groupPath" }
                }
            } }),
            "ImportBlocksFromDirectory" or "ImportPlcProgramFromDirectory" => BatchImportTests.Payload(operation == "ImportPlcProgramFromDirectory", arguments),
            "ExportPlcWatchTable" or "ExportTechnologyObject" => Serialize(new PlcSpecialExportResult {
                Executed = execute, ProjectFile = execute ? project : "C:/Projects/Example.ap17", SoftwarePath = PathArgument("softwarePath"),
                ObjectPath = PathArgument(operation == "ExportPlcWatchTable" ? "watchTableName" : "toName"),
                OutputFile = Path.GetFullPath((string)arguments["exportPath"]!), ReleaseKey = "17",
                Kind = operation == "ExportPlcWatchTable" ? "watch-table" : "technology-object",
                Scope = operation == "ExportPlcWatchTable" ? SupplementaryReadContract.WatchScope : SupplementaryReadContract.TechnologyRootScope,
                PlanHash = execute ? (string)arguments["expectedPlanHash"]! : new string('a', 64), Status = execute ? "exported" : "planned",
                MethodEvidence = "static-sdk-signature-verified", SemanticsEvidence = "official-manual-source-candidate"
            }),
            "ExportBlocks" or "ExportTypes" or "ExportTagTables" => Serialize(new PlcBatchExportResult {
                Executed = execute, ProjectFile = project, SoftwarePath = PathArgument("softwarePath"), GroupPath = PathArgument("groupPath"),
                Recursive = (bool?)arguments["recursive"] ?? false, InventoryHash = execute ? (string)arguments["expectedInventoryHash"]! : new string('a', 64)
            }),
            "Disconnect" => Serialize(new PlcDisconnectResult()),
            "ReleaseClosedProject" => null,
            "Attach" => Serialize(new PlcConnectionResult { AttemptedPids = [(int)arguments["processId"]!] }),
            "ReadBlockInfo" => Serialize(new PlcBlockDetails { Name = "Object", TypeName = "PlcObject", Attributes = [] }),
            "ReadTypeInfo" => Serialize(new PlcTypeDetails { Name = "Object", TypeName = "PlcObject", Attributes = [] }),
            "ReadProjectTree" => JsonValue.Create("Project\n  Device: PLC_1"),
            "ListProjects" or "ListTags" or "ListUserConstants" or "ListSystemConstants" => new JsonArray(),
            "ReadBlockHierarchy" => Serialize(new PlcBlockHierarchy { Name = "Program blocks", Groups = [], Blocks = [] }),
            _ when operation.StartsWith("Read", StringComparison.Ordinal) => new JsonArray(),
            _ => CatalogWorkerReplies.Create(operation, arguments, "17", project)
        };
        if (ValidateReplies)
        {
            try { WorkerProtocol.ValidateExchangeResult(operation, arguments, reply); }
            catch (Exception failure) { return Task.FromException<JsonNode?>(failure); }
        }
        return Task.FromResult(reply);
    }
    public void Dispose() { }
}
