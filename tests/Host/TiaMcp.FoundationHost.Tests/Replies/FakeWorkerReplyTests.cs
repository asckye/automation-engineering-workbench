using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.PlcWorker;
using Xunit;

public sealed class FakeWorkerReplyTests
{
    private const string Project = @"C:\Projects\Reviewed.ap21";

    public static IEnumerable<object[]> Replies()
    {
        var producers = new[] { typeof(IPortalSession), typeof(IPlcProgram), typeof(IPlcData) }
            .SelectMany(facet => facet.GetMethods()).ToDictionary(method => method.Name, method => method.ReturnType);
        producers.Add("SearchHardwareCatalog", typeof(PlcHardwareCatalogSearchResult));
        producers.Add("AddDeviceWithFallback", typeof(PlcDeviceAddResult));
        foreach (var operation in new[] { "ImportBlocks", "ImportTypes", "ImportTagTables" })
            producers[operation] = typeof(PlcScopedMutationResult);
        // ISSUE-29: the host-internal release has no tool and returns nothing (AdapterRoot.ReleaseClosedProject is void).
        producers.Add("ReleaseClosedProject", typeof(void));
        foreach (string operation in WorkerOperations.Names)
            yield return [operation, producers[operation]];
    }

    [Theory, MemberData(nameof(Replies))]
    public async Task Reply_matches_the_worker_serialization_and_request(string operation, Type producer)
    {
        var definition = producer == typeof(void) ? null : FoundationTools.Definitions.First(d => d.Operation == operation);
        var args = new JsonObject();
        foreach (var argument in definition?.Arguments ?? [])
        {
            args[argument.Name] = argument.Name switch {
                "expectedProjectFile" when argument.Required => Project,
                "projectName" => "Reviewed",
                "path" when operation == "OpenProject" => Project,
                "directoryPath" => @"C:\Projects",
                "plc" or "softwarePath" => "devices/Line/PLC%2fA",
                "groupPath" when operation is "DeletePlcExternalSource" or "PlanPlcExternalSourceImport" or "ImportPlcExternalSource" => "",
                "groupPath" or "blockGroupPath" => "Groups/Line%2f1",
                "recursive" => true,
                "processId" => 456,
                "exportPath" when operation is "ExportPlcWatchTable" or "ExportTechnologyObject" or "ExportTagTable"
                    => Path.GetFullPath("exports/reviewed.xml"),
                "exportPath" => Path.GetFullPath("exports"),
                "importPath" when operation is "ImportBlocks" or "ImportTypes" or "ImportTagTables" => Path.GetFullPath("imports/example.xml"),
                "importPath" or "dir" or "sourceDir" => Path.GetFullPath("imports"),
                "dataType" => "Bool",
                "address" => "%M0.0",
                "value" => "true",
                "externalSourceName" => "Pump.scl",
                "filePath" or "allowedFilePath" => @"C:\Sources\Pump.scl",
                "preferredMlfb" => "6ES7513-1AM03-0AB0",
                "preferredVersion" => "V3.0",
                "fileNamesWithoutExtension" => new JsonArray("Pump", "Valve"),
                "fileNameWithoutExtension" => "Pump",
                _ => argument.Required ? JsonValue.Create("Example") : JsonSerializer.SerializeToNode(argument.Default)
            };
        }
        using var worker = new FakeWorker();
        bool isMutation = typeof(PlcMutationResult).IsAssignableFrom(producer);
        var preview = await worker.Call(operation, args, default);
        CheckReply(preview);
        if (!args.ContainsKey("dryRun")) return;

        args["dryRun"] = false;
        args["confirm"] = true;
        args["expectedProjectFile"] = isMutation || producer == typeof(PlcBatchExportResult)
            ? Project : (string?)(preview!["ProjectFile"] ?? preview["Items"]?[0]?["Preview"]?["ProjectFile"]);
        if (preview!["PlanHash"] is { } hash) args["expectedPlanHash"] = hash.DeepClone();
        if (preview["InventoryHash"] != null) args["expectedInventoryHash"] = new string('c', 64);
        if (producer == typeof(PlcBatchImportResult))
            args["importOrder"] = new JsonArray(preview["Items"]![0]!["RelativePath"]!.DeepClone());
        if (operation == "PlanPlcExternalSourceImport")
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.Call(operation, args, default));
            return;
        }
        CheckReply(await worker.Call(operation, args, default));

        void CheckReply(JsonNode? reply)
        {
            if (producer == typeof(void))
                Assert.Null(reply);
            else if (producer == typeof(string))
                Assert.Equal("Project\n  Device: PLC_1", reply!.GetValue<string>());
            else if (producer.IsArray)
                Assert.Empty(Assert.IsType<JsonArray>(reply));
            else
            {
                var expected = JsonNode.Parse(WorkerJson.Serialize(ExpectedObject(producer)))!.AsObject();
                Assert.Equal(expected.Select(p => p.Key).Order(StringComparer.Ordinal),
                    Assert.IsType<JsonObject>(reply).Select(p => p.Key).Order(StringComparer.Ordinal));
            }
            WorkerProtocol.ValidateExchangeResult(operation, args, reply);
            if (isMutation)
            {
                Assert.Equal(operation, (string?)reply!["Operation"]);
                Assert.Equal((string?)args["exportPath"], (string?)reply["OutputFile"]);
                string[] affected = (string?)args["tagTableName"] is { } table ? [table] : [];
                Assert.Equal(affected, reply["AffectedNames"]!.AsArray().Select(name => (string)name!));
            }
        }
    }

    private static object? ExpectedObject(Type producer) => producer == typeof(PlcScopedMutationResult)
        ? new PlcScopedMutationResult { PlanHash = new string('a', 64), TargetState = [] }
        : Activator.CreateInstance(producer);

    [Fact]
    public async Task Save_defaults_to_preview_and_uses_the_requested_project_when_supplied()
    {
        using var worker = new FakeWorker();
        var args = new JsonObject();
        var preview = await worker.Call("SaveProject", args, default);
        Assert.False((bool)preview!["Executed"]!);
        Assert.Equal(@"C:\Projects\Example.ap17", (string?)preview["ProjectFile"]);
        args["expectedProjectFile"] = Project;
        Assert.Equal(Project, (string?)(await worker.Call("SaveProject", args, default))!["ProjectFile"]);
        args["dryRun"] = false;
        var applied = await worker.Call("SaveProject", args, default);
        Assert.True((bool)applied!["Executed"]!);
        Assert.Equal(Project, (string?)applied["ProjectFile"]);
    }

    [Fact]
    public async Task Batch_export_validation_returns_its_failure_on_the_task()
    {
        using var worker = new FakeWorker();
        var args = new JsonObject {
            ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = Project, ["expectedInventoryHash"] = "invalid",
            ["softwarePath"] = "devices/PLC", ["groupPath"] = "Blocks", ["exportPath"] = Path.GetFullPath("exports")
        };
        var call = worker.Call("ExportBlocks", args, default);
        Assert.True(call.IsFaulted);
        await Assert.ThrowsAsync<InvalidDataException>(() => call);
    }

    [Fact]
    public async Task Only_the_opted_out_instance_can_return_an_invalid_attach_acknowledgement()
    {
        var args = new JsonObject { ["processId"] = 0 };
        using var uncheckedWorker = new FakeWorker { ValidateReplies = false };
        var reply = await uncheckedWorker.Call("Attach", args, default);
        Assert.Throws<IOException>(() => WorkerProtocol.ValidateExchangeResult("Attach", args, reply));
        using var worker = new FakeWorker();
        await Assert.ThrowsAsync<IOException>(() => worker.Call("Attach", args, default));
    }
}
