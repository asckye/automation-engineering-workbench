extern alias toolpipeline;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Contracts.Paging;
using TiaMcp.FoundationHost.Tests;
using TiaMcp.PlcWorker;
using EnvironmentDoctor = toolpipeline::TiaMcpServer.Runtime.EnvironmentDoctor;

internal static class CatalogWorkerReplies
{
    internal const string ExistingExternalSource = "FixtureSource.scl";

    // C2 verifies these operation/type pairs against the production HardwareFamilyWire predicates.
    private static readonly Dictionary<string, Type> FamilyTypes = WorkerReplyContractTests.Operations()
        .ToDictionary(row => (string)row[0], row => (Type)row[1], StringComparer.Ordinal);
    private static readonly Dictionary<string, Type> AdapterTypes = new[] { typeof(IPortalSession), typeof(IPlcProgram), typeof(IPlcData) }
        .SelectMany(facet => facet.GetMethods()).ToDictionary(method => method.Name, method => method.ReturnType, StringComparer.Ordinal);

    internal static JsonNode? Create(string operation, JsonObject args, string release, string project)
    {
        string Text(string key) => (string?)args[key] ?? "";
        string software = Text("softwarePath");
        bool dryRun = (bool?)args["dryRun"] ?? operation != "BindProject";
        if (operation == "HostObserve")
        {
            // Mirror the native WorkerObservations projections, including the nullable reflection guard result.
            object? facts = Text("operation") switch {
                "environment" => JsonSerializer.SerializeToNode(new[] { new EnvironmentDoctor.Check {
                    Id = "tia-install", Ok = true, NameEn = "TIA Portal installation", DetailEn = "Fixture installation."
                } }, new JsonSerializerOptions { IncludeFields = true })!,
                "group" => true,
                "reflection" => new { guard = true, DescribeService = true, InvokeService = true, InvokeObject = true, probe = true },
                "reflection-deny" => (string?)args["arguments"]!["method"] switch {
                    "GetAttribute" => null,
                    "ForceValue" or "Create" or "WriteValue" => "Operation denied.",
                    _ => throw new NoFixtureReply(operation + "/reflection-deny/" + args["arguments"]!["method"])
                },
                "session.GetState" => new TiaMcpServer.Siemens.State { IsConnected = true, Project = Path.GetFileNameWithoutExtension(project), Session = "-" },
                _ => throw new NoFixtureReply(operation + "/" + Text("operation"))
            };
            return JsonNode.Parse(WorkerJson.Serialize(facts));
        }
        if (operation == "plc-analysis.ExportBlockDocument")
        {
            string directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project)!, "observations", Guid.NewGuid().ToString("N"))).FullName;
            string xml = Path.Combine(directory, "Block.xml");
            File.Copy(CatalogExampleFiles.BlockXml, xml);
            return JsonNode.Parse(WorkerJson.Serialize(new BlockDocumentExportReply { TempDir = directory, XmlPath = xml }));
        }
        if (WorkerOperations.IsFamilyOperation(operation)) return Family(operation, args);
        object? reply = operation switch {
            "CompileSoftware" => Compile(),
            "ImportBlocks" or "ImportTypes" or "ImportTagTables" => new PlcScopedMutationResult {
                ProjectFile = project, Executed = !dryRun, Operation = operation, InputFile = Text("importPath"),
                TargetState = [], PlanHash = TargetStatePolicy.PlanHash(release, project, operation, software, Text("unitName"),
                    Text(operation == "ImportTagTables" ? "folderPath" : "groupPath"), (bool?)args["overwrite"] == true,
                    args["swImportOptions"]?.Deserialize<string[]>(), args["importOptions"]?.Deserialize<string[]>(), new string('0', 64), []) },
            "ReadState" => new PlcRuntimeState { ReleaseKey = release, ProjectFile = project, ProcessId = 123, IsAttached = true },
            "ReadPortalProcessProjects" => new PlcProcessQuery { ReleaseKey = release },
            "ReadPortalConnectReadiness" => new PlcConnectReadiness { ReleaseKey = release, ProcessId = (int)args["processId"]!,
                Readiness = "not-found", Reason = "No matching fixture process." },
            "Attach" => new PlcConnectionResult { AttemptedPids = [(int)args["processId"]!] },
            "ReadBlockInfo" => new PlcBlockDetails { Name = Path.GetFileName(Text("blockPath")), Path = Text("blockPath"), TypeName = "FC",
                ProgrammingLanguage = "LAD", Attributes = [], IsConsistent = true },
            "ReadTypeInfo" => new PlcTypeDetails { Name = Path.GetFileName(Text("typePath")), Path = Text("typePath"), TypeName = "PlcStruct", Attributes = []
            },
            "ReadSoftwareInfo" => new PlcSoftwareDetails { Name = software, Meta = new { softwarePath = software, scope = "software" } },
            "ReadSoftwareTree" => new PlcSoftwareTreeDetails { Tree = software, Meta = new { softwarePath = software, scope = "software",
                paths = new[] { new { name = "Blocks", kind = "block-group", path = software + "/blocks", objectPath = "", selectorParameter = "groupPath" } }
                } },
            "ReadWatchTableNames" or "ReadTechnologyObjects" => new PlcSupplementaryReadResult { SoftwarePath = software, ReleaseKey = release,
                Scope = operation == "ReadTechnologyObjects" ? PlcSupplementaryReadPolicy.TechnologyReadScope(release) : PlcSupplementaryReadPolicy.WatchScope
                },
            "ExportBlocks" or "ExportTypes" or "ExportTagTables" => new PlcBatchExportResult { Executed = !dryRun, ProjectFile = project,
                SoftwarePath = ObjectPathEncoding.NormalizePath(software), GroupPath = ObjectPathEncoding.NormalizePath(Text("groupPath")),
                Recursive = (bool?)args["recursive"] == true, InventoryHash = PlcBatchExportPolicy.Hash(software + "\n" + Text("groupPath")) },
            "SearchHardwareCatalog" => PlcHardwareCatalogPolicy.Search(release, Text("keyword"), (int)args["limit"]!, _ => [], (int?)args["offset"] ?? 0),
            "AddDeviceWithFallback" => Device(args, release, project),
            "ExportPlcWatchTable" or "ExportTechnologyObject" => PlcSpecialExportPolicy.Run(
                operation == "ExportPlcWatchTable" ? "watch-table" : "technology-object", release, project, software,
                Text(operation == "ExportPlcWatchTable" ? "watchTableName" : "toName"), Text("exportPath"), true, dryRun, "", () => {}, _ =>
                    throw new InvalidOperationException()),
            "DeletePlcExternalSource" => PlcExternalSourceDeletePolicy.Run(new() { Release = release, Project = project, ProcessId = 123,
                Software = software, Group = Text("groupPath"), Name = Text("externalSourceName"), RootIdentity = software },
                () => [new() { Name = ExistingExternalSource, Identity = "fixture-source", ParentVerified = true }], () => {}, _ => {}, _ =>
                    throw new InvalidOperationException()),
            "PlanPlcExternalSourceImport" => PlcExternalSourceImportPolicy.Plan(new() { Release = release, Project = project, ProcessId = 123,
                Software = software, Group = Text("groupPath"), File = Text("filePath"), AllowedFile = Text("filePath") }, File.OpenRead, () => [], () => {}),
            "ImportPlcExternalSource" => ImportSource(Text("filePath"), release, project, software),
            "GenerateBlocksFromExternalSource" => PlcExternalSourceWorkflowPolicy
                .Generate(new() { Operation = operation, Release = release, ProjectFile = project,
                ProcessId = 123, SoftwarePath = software, SourceName = Text("externalSourceName"), SourceIdentity = "source-1" },
                dryRun, "", false, "", () => [], () => {}, () => throw new InvalidOperationException(), () => [], _ => false),
            "ImportBlocksFromDirectory" or "ImportPlcProgramFromDirectory" => PlcBatchImportPolicy.Run(new PlcBatchImportRequest {
                Release = release, Project = project, ProcessId = 123, Software = software, Directory =
                    Text(operation == "ImportBlocksFromDirectory" ? "dir" : "sourceDir"),
                BlockGroup = Text(operation == "ImportBlocksFromDirectory" ? "groupPath" : "blockGroupPath"), Program =
                    operation == "ImportPlcProgramFromDirectory",
                Regex = Text("regexName"), Order = args["importOrder"]?.AsArray().Select(v => (string)v!).ToArray() ?? [] }, [], () => {}, (_, _) =>
                    throw new InvalidOperationException()),
            "ExportAsDocuments" => PlcDocumentExportPolicy.Run(release, project, software, Text("blockPath"), Text("exportPath"), "LAD", true,
                dryRun, "", () => {}, (_, _) => throw new InvalidOperationException()),
            "ExportBlocksAsDocuments" => PlcBatchDocumentExportPolicy.Run(release, project, software, Text("groupPath"), (bool?)args["recursive"] == true,
                Text("exportPath"), (int?)args["maxItems"] ?? 128, dryRun, "",
                    [new() { Path = Text("groupPath").TrimEnd('/') + "/Main", Language = "LAD", Consistent = true }], () => {}),
            "ImportFromDocuments" => Document(Text("fileNameWithoutExtension")).Run(),
            "ImportBlocksFromDocuments" => PlcBatchDocumentImportPolicy
                .Run(args["fileNamesWithoutExtension"]!.AsArray().Select(v => Document((string)v!)).ToArray(), dryRun, "", false, ""),
            WorkerOperations.BlockPage => new PlcBlockPage(),
            _ when AdapterTypes.TryGetValue(operation, out var type) => type == typeof(PlcMutationResult)
                ? new PlcMutationResult { ProjectFile = project, Executed = !dryRun, Operation = operation,
                    OutputFile = (string?)args["exportPath"], AffectedNames = args["tagTableName"] is JsonValue table ? [(string)table!] : [] }
                : type == typeof(void) ? null : type == typeof(string) ? "Fixture"
                : type.IsArray ? Array.CreateInstance(type.GetElementType()!, 0) : Activator.CreateInstance(type),
            _ => throw new NoFixtureReply(operation)
        };
        if (AdapterTypes.TryGetValue(operation, out var contract) && contract != typeof(void) && !contract.IsInstanceOfType(reply))
            throw new InvalidDataException($"{operation} requires {contract.Name}, fixture returned {reply?.GetType().Name}.");
        return JsonNode.Parse(WorkerJson.Serialize(reply));

        PlcCompileResult Compile()
        {
            string scope = Text("scope"), path = ObjectPathEncoding.NormalizePath(Text("scopePath")), unit = Text("unitName");
            PlcCompileResult result = scope is "" or "software" ? new PlcCompileResult() : new PlcScopedCompileResult {
                Scope = scope, ScopePath = path, UnitName = unit, Compilable = true,
                ResolvedObject = software + (scope == "unit" ? "/units/" + path :
                    (unit.Length == 0 ? "" : "/units/" + ObjectPathEncoding.EncodeSegment(unit)) + "/blocks/" + path)
            };
            result.ProjectFile = project;
            result.Executed = !dryRun;
            if (!dryRun) { result.State = "Success"; result.ErrorCount = 0; result.WarningCount = 0; }
            return result;
        }

        PlcDocumentImportContext Document(string name)
        {
            var request = new PlcDocumentImportRequest { Release = release, Project = project, ProcessId = 123, Software = software,
                Group = Text("groupPath"), Directory = Text("importPath"), Name = name, TargetIdentity = software };
            return new() { Request = request, Scan = () => PlcDocumentImportPolicy.Scan(request), Open = File.OpenRead, Inventory = () => [],
                Collision = _ => false, Exists = _ => false, Recheck = () => {}, Import = () => throw new InvalidOperationException() };
        }
    }

    private static PlcExternalSourceImportResult ImportSource(string path, string release, string project, string software)
    {
        using var input = File.OpenRead(path);
        return PlcExternalSourceWorkflowPolicy.Import(new() { Operation = "ImportPlcExternalSource", Release = release, ProjectFile = project, ProcessId = 123,
            SoftwarePath = software, FilePath = path, RequestedSourceName = Path.GetFileName(path) }, input, true, "", false, "",
            () => [], () => {}, (_, _) => throw new InvalidOperationException());
    }

    private static PlcDeviceAddResult Device(JsonObject args, string release, string project)
    {
        string article = (string)args["preferredMlfb"]!, version = (string?)args["preferredVersion"] ?? "";
        var request = new PlcDeviceAddRequest { Release = release, Project = project, ProcessId = 123, RootIdentity = "fixture-device-root",
            PreferredMlfb = article, PreferredVersion = version, Name = (string)args["deviceName"]!, Family = (string?)args["deviceFamily"] ?? "S7-1500" };
        string id = article.StartsWith("OrderNumber:") ? article : $"OrderNumber:{article}/{version}";
        string[] parts = id["OrderNumber:".Length..].Split('/');
        return PlcDeviceAddPolicy.Run(request, () => [new() { TypeIdentifier = id, ArticleNumber = parts[0], Version = parts[1] }],
            () => [], () => {}, (_, _) => throw new InvalidOperationException());
    }

    private static JsonNode? Family(string operation, JsonObject args)
    {
        string method = operation[(operation.IndexOf('.') + 1)..];
        string? action = (string?)args["request"]?["Operation"];
        if (method == "ReadHardwareIoAddresses")
            return JsonNode.Parse(WorkerJson.Serialize(new[] { new IoAddressInfo { IoType = "Input", StartAddress = 0, Length = 2 } }));
        if (FamilyTypes.TryGetValue(method, out var type))
        {
            var dto = FamilyReplyShapes.Populate(Activator.CreateInstance(type)!);
            var meta = new Dictionary<string, object?> { ["success"] = true, ["apiCallSuccess"] = true, ["operationSuccess"] = true };
            switch (dto)
            {
                case HmiReply hmi:
                    hmi.Value = action is "ListHmiScreens" or "ListHmiTags" or "ListHmiTagTables" or "ListHmiConnections" or "ListUnifiedHmiApiTypes"
                        ? Array.Empty<string>() : new HmiMessage { Message = "Fixture", Meta = meta };
                    break;
                case OnlineReply online when action == "ManagePlcDataBlockSnapshot":
                    meta["action"] = (string)args["request"]!["Action"]!;
                    online.Value = new HmiMessage { Message = "Fixture", Meta = meta };
                    break;
                case OnlineReply online:
                    online.Value = action == "CompareSoftwareToOnline"
                        ? new OnlineCompareResult { IsOnline = true, Entries = [], Summary = new(), Truncated = false, Message = "Fixture", Meta = meta }
                        : new OnlineStateResult { State = "Offline", IsOnline = false, IsReachable = true, Message = "Fixture", Meta = meta };
                    break;
                case LibraryReply library:
                    library.Step = new() { Message = "Fixture", Meta = meta };
                    library.Probe = new() { Ok = true, Message = "Fixture", Members = [], MasterCopies = [], Types = [], Folders = [], Warnings = [] };
                    break;
                case OpennessReflectionReply reflection: reflection.Observation = new() { Message = "Fixture", Meta = meta }; break;
                case PlcSoftwareReply plc:
                    plc.Found = true; plc.Queried = true; plc.Names = []; plc.References = []; plc.Data = new(); plc.Report = new() {
                        Ok = true, Data = new(), Meta = meta };
                    if (action == "DescribePlcBlockLogic")
                    {
                        string folder = (string)args["request"]!["FilePath"]!;
                        if (Path.GetDirectoryName(folder) != TiaOpenness.Shared.DataLocations.Current.TempDirectory)
                            throw new InvalidDataException("Unexpected block export directory.");
                        File.Copy(CatalogExampleFiles.BlockXml, Path.Combine(folder, "Block.xml"));
                        plc.Data = new() { ["Name"] = "MCP_RC_FC", ["ProgrammingLanguage"] = "LAD", ["Warnings"] = Array.Empty<string>() };
                    }
                    break;
                case PlcB5Reply b5: b5.Ok = true; b5.Blocks = []; b5.Meta = meta; b5.Data = meta; break;
            }
            return JsonNode.Parse(WorkerJson.Serialize(dto));
        }
        object? typed = method switch {
            "ReadHardwareIpAddress" => new HardwareIpReply { Found = true, Device = "PLC_1", IpAddress = "127.0.0.1" },
            "HardwarePlugModule" => new HardwarePlugResult { Ok = true, Message = "Fixture" },
            "ReadHardwareOwnerCandidates" or "ReadHardwareWhitelistedServices" => new HardwareProbeReply { Lines = ["PLC_1"] },
            _ => null
        };
        if (typed != null) return JsonNode.Parse(WorkerJson.Serialize(typed));
        Type? other = method switch {
            "HardwareDescribeDevices" => typeof(HardwareDeviceDescription[]),
            "HardwareDescribeDeviceAt" or "HardwareDescribeItemAt" => typeof(HardwareDeviceDescription),
            "HardwareLegacySearchInstalledGsdDevices" => typeof(DeviceCreationRules.GsdMatch[]),
            "HardwareLegacySearchHardwareCatalog" => typeof(HardwareCatalogEntry[]),
            "SetHardwareIoAddress" => typeof(IoAddressWriteReply),
            "ExportHardwareAml" => typeof(HardwareAmlExportReply),
            "DescribeHardwareIoChildren" or "HardwareReadPlcNames" => typeof(string[]),
            "HardwareReadItemTree" or "HardwareCreateDevice" or "HardwareProbeConnectDeviceNodesToSubnet" or "BeginEngineeringTransaction" => typeof(string),
            "EnsureOpennessUserGroup" or "ArchiveSaveProjectCopy" or "ReadEngineeringTransaction" => typeof(bool),
            "CommitEngineeringTransaction" or "DisposeEngineeringTransaction" => typeof(void),
            _ => null
        };
        // For resolves the documented untyped producers by name. System.Object supplies no DTO shape.
        var alternatives = FamilyReplyShapes.For(operation, (other ?? typeof(object)).FullName!);
        foreach (var (request, reply) in alternatives
                .OrderByDescending(row => row.Item2 is JsonObject data && ((bool?)data["ok"] == true || (bool?)data["found"] == true)))
        {
            if (request["request"] is JsonObject selectors && !selectors.All(p => JsonNode.DeepEquals(args["request"]?[p.Key], p.Value))) continue;
            var sample = reply?.DeepClone();
            if (method == "HardwareLegacyDumpDeviceAttributes" && sample is JsonObject attributes)
            {
                attributes["found"] = true;
                attributes["device"] = args["devicePath"]?.DeepClone();
                attributes["itemCount"] = 0;
                attributes["totalAttributes"] = 0;
                attributes["writableAttributes"] = 0;
                attributes["items"] = new JsonArray();
            }
            return JsonNode.Parse(WorkerJson.Serialize(sample));
        }
        throw new NoFixtureReply(operation);
    }
}
