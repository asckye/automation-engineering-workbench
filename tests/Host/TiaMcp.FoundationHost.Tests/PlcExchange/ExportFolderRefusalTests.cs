using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Logic.V4;
using TiaMcp.McpSdk;
using Xunit;

namespace TiaMcp.FoundationHost.Tests.PlcExchange;

// The service may write where TIA Portal may not (#37). TIA's refusal has no type or code, so the rights of the folder decide.
public sealed class ExportFolderRefusalTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tia-export-folder-" + Guid.NewGuid().ToString("N"))).FullName;

    private static void Protect(string folder) => DataLocations.OverrideForTests.Value = DataLocations.Resolve(AppContext.BaseDirectory,
        Path.Combine(Path.GetTempPath(), "tia-export-data"), Path.GetTempPath(), Path.GetTempPath(),
        path => !path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    public void Dispose() { DataLocations.OverrideForTests.Value = null!; Directory.Delete(root, true); }

    [Theory]
    [InlineData("xml")]
    [InlineData("document")]
    [InlineData("documents")]
    public void An_export_that_TIA_cannot_write_is_refused_and_leaves_no_staging_folder(string route)
    {
        bool partial = false;
        void Export(string folder)
        {
            if (partial) File.WriteAllText(Path.Combine(folder, "export.xml"), "<Document>");
            throw new InvalidOperationException("Localized refusal.");
        }
        string output = Path.Combine(root, "Result");
        string? Run() => route switch
        {
            "xml" => PlcExportPublication.Publish(new FileInfo(output + ".xml"), file => Export(file.DirectoryName!)),
            "document" => Document(dry: false, Document(dry: true, "").PlanHash).Status,
            _ => Documents(dry: false, Documents(dry: true, "").PlanHash).Status
        };
        PlcDocumentExportResult Document(bool dry, string hash) => PlcDocumentExportPolicy.Run("21", "C:/Line.ap21", "PLC_1", "Main", output, "LAD",
            true, dry, hash, () => { }, (folder, _) => { Export(folder.FullName); return []; }, (_, _) => { });
        PlcBatchDocumentExportResult Documents(bool dry, string hash) => PlcBatchDocumentExportPolicy.Run("21", "C:/Line.ap21", "PLC_1", "", false, output, 8,
            dry, hash, [new() { Path = "Main", Language = "LAD", Consistent = true, Export = (folder, _) => { Export(folder.FullName); return []; } }],
            () => { }, (_, _) => { });

        Protect(root);
        var refusal = Assert.Throws<AdapterPreconditionException>(Run);
        Assert.Equal(AdapterPreconditionException.FolderNotWritableCondition, refusal.Condition);
        Assert.Contains(root, refusal.Message);
        Assert.Contains("Choose a folder", refusal.Message);
        Assert.Empty(Directory.GetFileSystemEntries(root));

        // A staged file is evidence: the export stays a failure and keeps its folder.
        partial = true;
        Assert.IsNotType<AdapterPreconditionException>(Record.Exception(Run));
        Assert.Single(Directory.GetFiles(root, "export.xml", SearchOption.AllDirectories));
        // Another failure in a folder that TIA can write stays a failure too.
        DataLocations.OverrideForTests.Value = null!;
        partial = false;
        Assert.IsNotType<AdapterPreconditionException>(Record.Exception(Run));
    }

    [Fact]
    public void The_refusal_reaches_the_client_as_ACCESS_DENIED_with_the_folder()
    {
        var refusal = AdapterPreconditionException.ExportFolderNotWritable(root);
        // A worker error, as ExportPlcBlocks or ExportPlcWatchTable raises it.
        var error = new WorkerOperationException(refusal.Message, -32603, "rejected-before-operation", new JsonObject {
            ["exceptionType"] = nameof(AdapterPreconditionException), ["condition"] = refusal.Condition, ["isArgument"] = false }.ToJsonString());
        var body = FoundationV4Result.Failure("21", "ExportPlcWatchTable", "call", true, true, null, error).Structured()!;
        Assert.Equal("ACCESS_DENIED", (string?)body["error"]!["code"]);
        Assert.Contains(root, (string?)body["error"]!["message"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]!["outcome"]);

        // The evidence of a step, as the alarm, supervision, OPC UA, HMI and project archive exports return it.
        var evidence = new Dictionary<string, object?> { ["mayHaveChanged"] = false, ["mayHaveWrittenFiles"] = true };
        ExportFolderRefusal.Record(refusal, evidence);
        var documented = HostBehavior.DocumentedRefusal(System.Text.Json.JsonSerializer.SerializeToNode(evidence)!.AsObject(), true, out bool unconfirmed)!;
        Assert.False(unconfirmed);
        Assert.Equal("ACCESS_DENIED", (string?)JsonNode.Parse(TiaMcp.Core.Protocol.V4.V4Json.Serialize(documented))!["code"]);
        Assert.Equal(refusal.Message, documented.Message);
    }

    // The single-file exports of 4.6.7: classic HMI objects, graphics and scripts, hardware services and AML, safety, DCC, SiVArc,
    // optional products, Test Suite, snapshots and certificates. Partial output or a folder that TIA can write keeps the failure.
    [Theory, InlineData("protected"), InlineData("partial"), InlineData("writable")]
    public void A_single_file_export_that_TIA_cannot_write_is_refused(string scenario)
    {
        string output = Path.Combine(root, "Export.xml");
        if (scenario != "writable") Protect(root);
        var error = Record.Exception(() => ExportFolderRefusal.Run(output, () => {
            if (scenario == "partial") File.WriteAllText(output, "<Document>");
            throw new InvalidOperationException("Localized refusal.");
        }));
        if (scenario == "protected")
        {
            var refusal = Assert.IsType<AdapterPreconditionException>(error);
            Assert.Equal((AdapterPreconditionException.FolderNotWritableCondition, root), (refusal.Condition, refusal.Folder));
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        else Assert.Equal("Localized refusal.", Assert.IsType<InvalidOperationException>(error).Message);
        Assert.True(ExportFolderRefusal.Run(output, () => true));
    }

    // Exports whose files TIA names itself (Unified tags and script modules): only a folder without a new entry is refused.
    [Theory, InlineData("protected"), InlineData("partial"), InlineData("writable")]
    public void A_folder_export_that_TIA_cannot_write_is_refused_unless_a_new_entry_appeared(string scenario)
    {
        File.WriteAllText(Path.Combine(root, "existing.hmi.yml"), "kept");
        if (scenario != "writable") Protect(root);
        var error = Record.Exception(() => ExportFolderRefusal.RunInFolder<object>(new DirectoryInfo(root), () => {
            if (scenario == "partial") File.WriteAllText(Path.Combine(root, "Tags.hmi.yml"), "partial");
            throw new InvalidOperationException("Localized refusal.");
        }));
        if (scenario == "protected") Assert.Equal(root, Assert.IsType<AdapterPreconditionException>(error).Folder);
        else Assert.Equal("Localized refusal.", Assert.IsType<InvalidOperationException>(error).Message);
    }

    // ExportUnifiedEngineeringList: a new destination folder is created, then TIA names the files itself.
    [Theory, InlineData(false), InlineData(true)]
    public void A_list_export_into_a_new_folder_that_TIA_cannot_write_is_refused(bool partial)
    {
        var destination = new DirectoryInfo(Path.Combine(root, "TextLists"));
        Protect(root);
        ExportFolderRefusal.CreateDirectory(destination.FullName);
        var error = Record.Exception(() => ExportFolderRefusal.RunInFolder<object>(destination, () => {
            if (partial) File.WriteAllText(Path.Combine(destination.FullName, "TextList.xlsx"), "partial");
            throw new InvalidOperationException("Localized refusal.");
        }));
        if (partial) Assert.IsType<InvalidOperationException>(error);
        else Assert.Equal(destination.FullName, Assert.IsType<AdapterPreconditionException>(error).Folder);
    }

    // A refusal inside a step tool (hardware, safety, optional products) becomes documented evidence with its folder.
    [Fact]
    public void A_step_tool_refusal_reaches_the_client_as_ACCESS_DENIED_with_the_folder()
    {
        Protect(root);
        var refusal = Assert.IsType<AdapterPreconditionException>(Record.Exception(() => ExportFolderRefusal.Run(Path.Combine(root, "Export.dat"),
            () => throw new InvalidOperationException("Localized refusal."))));
        var meta = new Dictionary<string, object?> { ["mayHaveChanged"] = false, ["mayHaveWrittenFiles"] = true };
        MutationEvidence.RecordStepFailure(refusal, meta);
        var documented = HostBehavior.DocumentedRefusal(System.Text.Json.JsonSerializer.SerializeToNode(meta)!.AsObject(), false, out _)!;
        var body = JsonNode.Parse(TiaMcp.Core.Protocol.V4.V4Json.Serialize(documented))!;
        Assert.Equal(("ACCESS_DENIED", root), ((string?)body["code"], (string?)body["details"]!["target"]));

        // A batch export (ExportHmiProgram) whose first object met the refusal stops with it.
        var evidence = new Dictionary<string, object?>();
        ExportFolderRefusal.Record(refusal, evidence);
        Assert.Equal(root, Assert.Throws<AdapterPreconditionException>(() => ExportFolderRefusal.ThrowRecorded(evidence)).Folder);
    }

    // A hardware step that met the refusal after it began writing (meta as HmiEngineeringSteps records it) maps to ACCESS_DENIED.
    [Fact]
    public void A_hardware_export_refusal_maps_through_the_contract_with_the_folder()
    {
        Protect(root);
        var refusal = Assert.IsType<AdapterPreconditionException>(Record.Exception(() => ExportFolderRefusal.Run(Path.Combine(root, "Diag.dat"),
            () => throw new InvalidOperationException("Localized refusal."))));
        var meta = new Dictionary<string, object?> { ["mayHaveChanged"] = false, ["mayHaveWrittenFiles"] = true, ["operationSuccess"] = false,
            ["apiCallSuccess"] = false, ["action"] = "export", ["dryRun"] = false };
        MutationEvidence.RecordStepFailure(refusal, meta);
        using var release = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareContract.UseRelease("21");
        var response = new TiaMcp.ToolPipeline.ModelContextProtocol.ResponseMessage {
            Message = "ExchangeSystemDiagnosticsSettings failed", Meta = System.Text.Json.JsonSerializer.SerializeToNode(meta)!.AsObject() };
        var body = TiaMcp.ToolPipeline.ModelContextProtocol.HardwareToolContract
            .MapResult("ExchangeSystemDiagnosticsSettings", response, true, true).Structured()!;
        Assert.Equal(("ACCESS_DENIED", root, "rejected-before-operation"),
            ((string?)body["error"]!["code"], (string?)body["error"]!["details"]!["target"], (string?)body["meta"]!["outcome"]));
    }

    // The caller's folder and the product folder both reach details.target, as the worker, the step evidence and the host report them.
    [Theory, InlineData(true), InlineData(false)]
    public void The_refusal_names_the_folder_in_details_target(bool callerFolder)
    {
        var refusal = callerFolder ? AdapterPreconditionException.ExportFolderNotWritable(root) : AdapterPreconditionException.FolderNotWritable(root);
        string? Target(TiaMcp.Core.Protocol.V4.Error error) => (string?)JsonNode.Parse(TiaMcp.Core.Protocol.V4.V4Json.Serialize(error))!["details"]!["target"];

        var worker = new WorkerOperationException(refusal.Message, -32603, "rejected-before-operation", TiaMcp.PlcWorker.WorkerJson.Evidence(refusal));
        var body = FoundationV4Result.Failure("21", "ExportPlcWatchTable", "call", true, true, null, worker).Structured()!;
        Assert.Equal(("ACCESS_DENIED", root, refusal.Message),
            ((string?)body["error"]!["code"], (string?)body["error"]!["details"]!["target"], (string?)body["error"]!["message"]));

        Assert.Equal(root, Target(HostBehavior.FolderRefusal(refusal)!));

        var evidence = new Dictionary<string, object?> { ["mayHaveChanged"] = false, ["mayHaveWrittenFiles"] = false };
        ExportFolderRefusal.Record(refusal, evidence);
        var documented = HostBehavior.DocumentedRefusal(System.Text.Json.JsonSerializer.SerializeToNode(evidence)!.AsObject(), true, out _)!;
        Assert.Equal((root, refusal.Message), (Target(documented), documented.Message));
        Assert.Equal(root, Assert.Throws<AdapterPreconditionException>(() => ExportFolderRefusal.ThrowRecorded(evidence)).Folder);

        // A refusal that does not name its folder keeps target null.
        var unnamed = AdapterPreconditionException.Failed(refusal.Message, AdapterPreconditionException.FolderNotWritableCondition, null);
        Assert.Null(Target(HostBehavior.FolderRefusal(unnamed)!));
    }
}
