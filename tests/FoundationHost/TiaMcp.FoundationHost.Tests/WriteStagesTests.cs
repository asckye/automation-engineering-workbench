extern alias toolpipeline;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.V4;
using TiaOpenness.Shared;
using Xunit;
using Engine = toolpipeline::TiaMcp.FoundationHost;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;

public sealed class WriteStagesTests
{
    private const string Pending = "not-done", Outside = "not-applicable";
    private static readonly string[] Keys = ["write", "readback", "compile", "save", "download", "behavior"];

    private static readonly IReadOnlyDictionary<string, string> PendingParts = new Dictionary<string, string>(StringComparer.Ordinal) {
        // Online, compound and project lifecycle writes
        ["ManageOnlineDriveFunctions"] = "b2",
        ["InvokeUnifiedOpenPipe"] = "b2",
        ["SetPlcWebOperatingMode"] = "b2",
        ["WritePlcWebVars"] = "b2",
        ["WriteUnifiedRuntimeTags"] = "b2",
        ["ManagePlcDataBlockSnapshot"] = "b2",
        ["SetPlcWatchTableModifyValue"] = "b2",
        ["UploadDeviceParameters"] = "b2",
        ["UploadStationFromPlc"] = "b2",
        ["RunTestSuiteCase"] = "b2",
        ["ManagePlcSimAdvancedInstance"] = "b2",
        ["RunPlcCompanionTool"] = "b2",
        ["RunPlcSimAdvancedTestScenario"] = "b2",
        ["RunPlcTestLibrary"] = "b2",
        ["WritePlcSimAdvancedTags"] = "b2",
        ["DownloadPlcToFolder"] = "b2",
        ["GeneratePlcLoadableFile"] = "b2",
        ["ApplyGenerationPlan"] = "b2",
        ["BuildProjectScaffold"] = "b2",
        ["SeedProjectFromReference"] = "b2",
        ["BuildAndImportPlcArtifact"] = "b2",
        ["ImportPlcBlockVerified"] = "b2",
        ["ApplyToolBatch"] = "b2",
        ["RunToolTransaction"] = "b2",
        ["ImportPlcTagTablesFromDirectory"] = "b2",
        ["CreateProject"] = "b2",
        ["RetrieveProjectArchive"] = "b2",
        ["ManageMultiuserSession"] = "b2",
    };

    [Fact]
    public void Every_catalog_write_class_tool_has_a_profile_a_reason_or_a_pending_part()
    {
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(CatalogExampleFiles.Repository, "manifest", "tools-list.json")))!["tools"]!.AsArray();
        var writes = catalog.Where(row => (string?)row!["operation"] is "WRITE" or "ONLINE-WRITE" or "EXECUTE" or "FILE" or "SESSION")
            .Select(row => (string)row!["name"]!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(302, writes.Length);
        Assert.Equal(writes.Length, writes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(WriteStages.NoStages, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), entry.Key));
        Assert.Equal(0, PendingParts.Values.Count(part => part == "b1b"));
        Assert.Equal(28, PendingParts.Values.Count(part => part == "b2"));
        // Sequence equality also detects overlapping categories, extra names and missing catalog entries.
        Assert.Equal(writes, WriteStages.Tools.Concat(WriteStages.NoStages.Keys).Concat(PendingParts.Keys).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_profiled_action_contract_has_the_reviewed_read_actions()
    {
        // Independent inventory from the published action descriptions and their contract write flags.
        // File exports and unsupported requests to edit Unified list entries are still write requests.
        var reviewed = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Review(string[] reads, params string[] tools)
        {
            foreach (var tool in tools) reviewed.Add(tool, reads);
        }
        Review([], "ExchangeCfcCharts", "ExchangePlcAlarmTextLists", "ExchangeSystemDiagnosticsSettings", "ExchangeTestSuiteCase",
            "ExchangeUnifiedScriptModules", "ExchangeUnifiedTags", "ManageCommunicationConnection", "ManageHardwareObject",
            "ManageIoSystem", "ManageLibraryType", "ManageNetworkDomain", "ManageOpcUaAccessControl", "ManagePlcUserGroup",
            "ManageProjectUserManagement", "ManageSinumerikArchive", "ManageSivarcRule", "ManageSivarcScreenLayout",
            "ManageTransferArea", "ManageUnifiedEngineeringObject", "ManageUnifiedHmiGroup", "ManageUnifiedOpcUaAlarmType",
            "ManageUnifiedPlantNode", "SetUnifiedGlobalScript", "SynchronizeLibrary");
        Review(["check", "read"], "ManageDriveTelegrams");
        Review(["checkConsistency", "read"], "ManageUmcUsers");
        Review(["checkTraceValidity", "checkValidity", "read"], "ManageSafetyFunction");
        Review(["checkValidity", "read"], "ManageSafetyActivationTest", "ManageSafetyFunctionCondition");
        Review(["compare", "read"], "ManageLibraryMasterCopy");
        Review(["findInstances", "read"], "ManageLibraryTypeVersion");
        Review(["list", "read"], "ManageClassicHmiGraphic", "ManagePlcDocuments", "ManagePlcExternalSources",
            "ManagePlcSoftwareUnit", "ManageUnifiedScreenItem");
        Review(["list", "read", "template"], "ManagePlcCertificate");
        Review(["read"], "ConfigureMotionHardwareConnection", "ImportUnifiedOpcUaAlarms", "ManageClassicHmiCycle",
            "ManageClassicHmiFolder", "ManageClassicHmiScreenObject", "ManageClassicHmiScript", "ManageDcbLibraries",
            "ManageDccBlock", "ManageDccChartInterface", "ManageDccChartPartition", "ManageDccPin", "ManageDeviceServiceObjects",
            "ManageDeviceUserGroup", "ManageDeviceUsers", "ManageDriveHardwareModule", "ManageDriveSafetyAcceptanceTest",
            "ManageDriveSecurity", "ManageLibraryFolder", "ManageMotionAxis", "ManageOpcUaInterface", "ManagePasswordPolicy",
            "ManagePlcAlarmTextList", "ManagePlcBlockProtection", "ManagePlcBlockWriteProtection", "ManagePlcProtection",
            "ManagePlcSafety", "ManagePlcTableEntries", "ManagePlcTagDefinition", "ManagePortInterconnection",
            "ManageProjectCompilationSettings", "ManageProjectLanguage", "ManageSafetyActivationTestGroup",
            "ManageSafetyGlobalSettings", "ManageSinumerikSafetyMode", "ManageSivarcBlockDefinition", "ManageSivarcRuleContainer",
            "ManageSivarcTableRule", "ManageStartdriveParameter", "ManageSyslogServers", "ManageTechnologyObject",
            "ManageUnifiedDynamization", "ManageUnifiedEvent", "ManageUnifiedListEntries", "ManageUnifiedLoggingTag",
            "ManageUnifiedObjectParts", "ManageUnifiedScreenLayout", "ManageWatchForceTableWebAccess");
        Review(["read", "readComposition"], "ManagePlcSupervision");
        Review(["read", "readEncoderConfiguration", "readMotorConfiguration"], "ManageDriveFunctions");
        Review(["read", "readEntries"], "ManageClassicHmiTextGraphicList");
        Review(["read", "readPackages"], "ManageTechnologyExtensions");
        Review(["read", "showInEditor"], "ManageTestSuiteCase");
        Review(["readCustomAttributes"], "ManageTeamcenterWorkflow");
        Review(["search"], "ManageTeamcenterDataset");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var profiles = WriteStages.Tools.ToHashSet(StringComparer.Ordinal);
        var readVerbs = reviewed.Values.SelectMany(reads => reads).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var release in CatalogApprovalSafetyTests.Releases)
        {
            var path = Path.Combine(CatalogExampleFiles.Repository, "manifest", "contracts", "v4", "baseline", release[0] + ".json");
            using var catalog = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var tool in catalog.RootElement.GetProperty("tools").EnumerateArray())
            {
                string name = tool.GetProperty("name").GetString()!;
                var schema = tool.GetProperty("inputSchema");
                if (!profiles.Contains(name) || !schema.GetProperty("properties").TryGetProperty("action", out var action)) continue;
                seen.Add(name);
                Assert.True(reviewed.TryGetValue(name, out var expected), $"Unreviewed action contract: {name}");
                var description = action.GetProperty("description").GetString()!;
                var declared = action.GetProperty("enum").EnumerateArray().Select(value => value.GetString()!).ToArray();
                Assert.NotEmpty(declared);
                foreach (string value in declared)
                    Assert.Matches(@"(?i)\b" + System.Text.RegularExpressions.Regex.Escape(value) + @"\b", description);
                var contractReads = declared.Where(value => WriteStages.IsReadAction(name, value)).Order(StringComparer.Ordinal);
                Assert.Equal(expected, contractReads);
                var declaration = new ModelContextProtocol.Protocol.Tool { Name = name, InputSchema = schema };
                foreach (string value in declared.Union(readVerbs, StringComparer.Ordinal).Append("undeclared"))
                {
                    bool read = Host.IsReadAction(declaration, JsonSerializer.SerializeToElement(new { action = value }));
                    Assert.True(read == expected!.Contains(value), $"{release[0]} {name}/{value}: read={read}");
                }
            }
        }
        Assert.Equal(reviewed.Keys.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
        var tools = JsonNode.Parse(File.ReadAllText(Path.Combine(CatalogExampleFiles.Repository, "manifest", "tools-list.json")))!["tools"]!.AsArray();
        var current = tools.Where(tool => tool!["parameters"]!.AsArray().Any(parameter => (string?)parameter == "action"))
            .Select(tool => (string)tool!["name"]!).Where(profiles.Contains);
        Assert.Equal(current.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Stamping_preserves_protocol_result_metadata()
    {
        var refusal = FoundationV4Result.Reject("21", "ManagePlcSoftwareUnit", "test-id",
            new Error("Unknown argument.", new InvalidArgumentDetails("undeclared", [])));
        var result = new CallToolResult {
            IsError = refusal.IsError, Meta = new JsonObject { ["fixture/correlation"] = "request-1" },
            StructuredContent = refusal.StructuredContent, Content = refusal.Content
        };
        var stamped = Host.WithWriteStages(result);
        Assert.NotSame(result, stamped);
        Assert.True(stamped.IsError);
        Assert.Same(result.Meta, stamped.Meta);
        Expect(stamped.StructuredContent!, "rejected-before-operation");
        Assert.Same(stamped, Host.WithWriteStages(stamped));
    }

    private static void Expect(JsonNode body, string outcome, string write = Pending, string readback = Pending,
        string compile = Pending, string save = Pending, string download = Pending, string behavior = Pending)
    {
        Assert.True((string?)body["meta"]?["outcome"] == outcome, body.ToJsonString());
        var stages = Assert.IsType<JsonObject>(body["meta"]!["stages"]);
        Assert.Equal(Keys.Order(), stages.Select(field => field.Key).Order());
        Assert.Equal(new[] { write, readback, compile, save, download, behavior }, Keys.Select(k => (string?)stages[k]));
    }

    private sealed class Worker(string release) : IFoundationSessionWorker, Engine.IEngineWorker
    {
        internal string Project => "C:/fixture.ap" + release;
        internal Func<string, JsonObject, JsonNode?>? Reply;
        internal int Calls, Writes;
        public bool Faulted => false;
        public bool Bundled => false;
        public bool SharedSession => false;
        public object SessionKey { get; } = new();
        public string ApprovalIdentity => Binding.ToJsonString();
        public JsonNode Binding => new JsonObject { ["identity"] = new JsonObject { ["projectPath"] = Project, ["processId"] = 42 } };
        public Engine.UnsettledCalls Unsettled { get; } = new();
        public Engine.LateCalls LateResults { get; } = new();
        public TiaMcp.Logic.ModelContextProtocol.ImportStagingSession? StagingOwner => null;
        public IDisposable? EnterRequest(RequestContext<CallToolRequestParams> request) => null;
        public Task<IDisposable?> AcquireLane(CancellationToken token) => Task.FromResult<IDisposable?>(null);
        public void ActivateLane(IDisposable? lane) { }
        public Task<IDisposable> Acquire(CancellationToken token) => Task.FromResult<IDisposable>(this);
        public JsonObject Snapshot() => new() { ["readiness"] = new JsonObject { ["ready"] = true } };
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new InvalidOperationException();
        public Task<Engine.EngineReply> Invoke(string id, string name, JsonObject args, bool preview, CancellationToken token)
            => throw new InvalidOperationException("Unexpected engine dispatch: " + name);
        public Task<JsonObject?> ReadSimulatorInstances(CancellationToken token)
            => Task.FromResult<JsonObject?>(DownloadSafetyPolicyTests.RunningInstance("192.0.2.10"));
        public Task<JsonNode?> Call(string operation, JsonObject args, CancellationToken token)
        {
            Calls++;
            if ((bool?)args["dryRun"] == false) Writes++;
            return Task.FromResult(Reply != null ? Reply(operation, args) : CatalogWorkerReplies.Create(operation, args, release, Project));
        }
        public void Dispose() { }
    }

    private static JsonObject Apply(Worker worker) => new() { ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = worker.Project };

    private static JsonObject Import(Worker worker, string name = "ImportPlcBlock")
    {
        var args = Apply(worker);
        args["softwarePath"] = "PLC";
        args[name == "ImportPlcTagTable" ? "folderPath" : "groupPath"] = "";
        args["importPath"] = CatalogExampleFiles.BlockXml;
        return args;
    }

    private static FoundationV4Tool Tool(string release, string name, Worker worker, bool approval = false,
        Func<PendingApproval, ApprovalSettings, CancellationToken, Task<ApprovalOutcome>>? wait = null)
    {
        var definition = FoundationTools.ForRelease(FoundationTools.Definitions.Single(d => d.Name == name), release);
        return new(new FoundationTool(definition, worker), release, () => new(approval, 1),
            wait ?? ((pending, settings, _) => Task.FromResult(new ApprovalOutcome(pending, !settings.Enabled, null))));
    }

    private static async Task<JsonNode> Call(McpServerTool tool, JsonObject args)
    {
        var result = await tool.InvokeAsync(SharedPipelineTests.Scope.Request(tool.ProtocolTool.Name, args));
        var body = result.StructuredContent!;
        Assert.True(JsonNode.DeepEquals(body, JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)));
        return body;
    }

    [Theory]
    [InlineData("ManagePlcExternalSources", "renameGroup", false, "UNSUPPORTED_CAPABILITY", true)]
    [InlineData("ManagePlcExternalSources", "renameGroup", true, "UNSUPPORTED_CAPABILITY", false)]
    [InlineData("ManagePlcExternalSources", "renameGroup", null, "UNSUPPORTED_CAPABILITY", false)]
    [InlineData("ManagePlcTagDefinition", "delete", false, "INVALID_ARGUMENT", true)]
    [InlineData("ManagePlcTagDefinition", "read", false, "INVALID_ARGUMENT", false)]
    [InlineData("ManagePlcExternalSources", "list", false, "INVALID_ARGUMENT", false)]
    [InlineData("ManagePlcExternalSources", "read", false, "INVALID_ARGUMENT", false)]
    public async Task Wrapped_admission_refusal_reports_stages_only_for_an_applied_write(
        string tool, string action, bool? dryRun, string error, bool expectStages)
    {
        using var fixture = new CatalogCallHarness("20");
        using var session = fixture.EnterSession();
        var args = new JsonObject { ["softwarePath"] = "PLC", ["action"] = action, ["confirm"] = true };
        if (dryRun.HasValue) args["dryRun"] = dryRun.Value;
        if (tool == "ManagePlcTagDefinition")
        {
            args["name"] = "Tag";
            args["kind"] = "tag";
            args["tablePath"] = "Tags";
        }
        var body = await Call(fixture.Tools.Single(t => t.ProtocolTool.Name == tool), args);
        Assert.Equal(tool, (string?)body["meta"]?["tool"]);
        Assert.Equal(error, (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Empty(fixture.Worker.Calls);
        if (expectStages) Expect(body, "rejected-before-operation");
        else Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory]
    [InlineData("ManagePlcSoftwareUnit", "read")]
    [InlineData("ManageTechnologyObject", "read")]
    [InlineData("ManageOpcUaInterface", "read")]
    [InlineData("ManageUnifiedScreenItem", "list")]
    [InlineData("ManageLibraryTypeVersion", "findInstances")]
    [InlineData("ManageDriveTelegrams", "check")]
    [InlineData("ManageDriveTelegrams", null)] // The declared default is read.
    public async Task Invalid_argument_on_a_profiled_read_is_refused_without_stages(string name, string? action)
    {
        using var fixture = new CatalogCallHarness("21");
        using var session = fixture.EnterSession();
        var tool = fixture.Tools.Single(t => t.ProtocolTool.Name == name);
        var args = new JsonObject { ["dryRun"] = false, ["undeclared"] = true };
        if (action != null) args["action"] = action;
        var body = await Call(tool, args);
        Assert.Equal(name, (string?)body["meta"]?["tool"]);
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]?["code"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]?["outcome"]);
        Assert.Equal("not-started", (string?)body["meta"]?["execution"]);
        Assert.Empty(fixture.Worker.Calls);
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"), body.ToJsonString());
    }

    [Fact]
    public async Task Unbound_group_alias_reports_its_own_refused_write()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var result = await fixture.Call("CreatePlcBlockGroup", new { softwarePath = "PLC", groupPath = "Group", dryRun = false });
        var body = result.StructuredContent!;
        Assert.Equal("CreatePlcBlockGroup", (string?)body["meta"]?["tool"]);
        Assert.Equal("PRECONDITION_FAILED", (string?)body["error"]?["code"]);
        Assert.Equal("connect-portal", (string?)body["error"]?["details"]?["condition"]);
        Assert.Equal(0, fixture.Worker.Calls);
        Expect(body, "rejected-before-operation");
        Assert.True(JsonNode.DeepEquals(body, JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)));
    }

    [Theory, InlineData("14sp1", "ImportPlcBlock"), InlineData("14sp1", "ImportPlcType"), InlineData("14sp1", "ImportPlcTagTable")]
    [InlineData("21", "ImportPlcBlock"), InlineData("21", "ImportPlcType"), InlineData("21", "ImportPlcTagTable")]
    public async Task Import_success_reports_write_done_and_later_stages_not_done(string release, string name)
    {
        using var worker = new Worker(release);
        var args = Import(worker, name);
        var input = Directory.CreateTempSubdirectory();
        try
        {
            if (name == "ImportPlcTagTable")
                args["importPath"] = Path.Combine(CatalogExampleFiles.Repository, "tests/FoundationHost/TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange",
                    release == "14sp1" ? "tags-v14sp1.xml" : "tags-v21.xml");
            else
            {
                string file = Path.Combine(input.FullName, "Part.xml");
                bool block = name == "ImportPlcBlock";
                File.WriteAllText(file, BatchImportTests.Xml("Part", block ? "FC" : "UDT", block ? 1 : null, producer: release == "14sp1" ? "V14 SP1" : "V21"));
                args["importPath"] = file;
            }
            Expect(await Call(Tool(release, name, worker), args), "succeeded", write: "done");
        }
        finally { input.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_preview_has_no_stages(string release)
    {
        using var worker = new Worker(release);
        var args = Import(worker);
        args["dryRun"] = true;
        var body = await Call(Tool(release, "ImportPlcBlock", worker), args);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Read_tool_has_no_stages(string release)
    {
        using var worker = new Worker(release);
        var body = await Call(Tool(release, "ListPlcBlocks", worker), new JsonObject { ["softwarePath"] = "PLC" });
        Assert.True((bool?)body["ok"], body.ToJsonString());
        Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Unprofiled_write_has_no_stages(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var result = await fixture.Call("CreateProject", new { dryRun = false, confirm = false, directoryPath = fixture.Root, projectName = "Fixture" });
        Assert.Equal("rejected-before-operation", (string?)result.StructuredContent?["meta"]?["outcome"]);
        Assert.False(result.StructuredContent!["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData("14sp1", true), InlineData("14sp1", false), InlineData("21", true), InlineData("21", false)]
    public async Task Offline_engineering_write_reports_its_stages(string release, bool verifiedAbsent)
    {
        string project = Path.Combine(CatalogExampleFiles.Repository, "Fixture.ap" + release);
        RecordingWorker? recording = null;
        using var worker = recording = new RecordingWorker(release, project, reply => {
            var dispatch = recording!.Calls[^1];
            if (dispatch.Operation != "plc-organisation.ExecutePlcOrganisation") return;
            var data = Assert.IsType<JsonObject>(reply!["Data"]);
            data["deleted"] = dispatch.NativeWrite;
            data["verifiedAbsent"] = dispatch.NativeWrite && verifiedAbsent;
        });
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker,
            approvalWait: (card, settings, _) => Task.FromResult(new ApprovalOutcome(card, !settings.Enabled, null)));
        using var session = fixture.EnterSession();
        var body = (await fixture.Call("DeletePlcBlock", new { dryRun = false, confirm = true, expectedProjectFile = project,
            softwarePath = "PLC", blockPath = "Main" })).StructuredContent!;
        Assert.Single(worker.Calls, call => call.Operation == "plc-organisation.ExecutePlcOrganisation" && call.NativeWrite);
        Assert.Equal(verifiedAbsent, (bool?)body["data"]?["evidence"]?["verifiedAbsent"]);
        Expect(body, verifiedAbsent ? "succeeded" : "unknown", write: verifiedAbsent ? "done" : "unknown", readback: verifiedAbsent ? "done" : Pending);
    }

    // Regression guard: a completed file export has no engineering stages.
    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task File_export_has_no_stages(string release)
    {
        using var worker = new Worker(release);
        var args = Apply(worker);
        args["softwarePath"] = "PLC";
        args["blockPath"] = "Main";
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            args["exportPath"] = directory.FullName;
            var body = await Call(Tool(release, "ExportPlcBlock", worker), args);
            Assert.True((string?)body["meta"]?["outcome"] == "succeeded", body.ToJsonString());
            Assert.Equal(1, worker.Writes);
            Assert.False(body["meta"]!.AsObject().ContainsKey("stages"));
        }
        finally { directory.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_refused_before_dispatch_reports_every_stage_not_done(string release)
    {
        using var worker = new Worker(release);
        var args = Import(worker);
        args.Remove("expectedProjectFile");
        var body = await Call(Tool(release, "ImportPlcBlock", worker, true), args);
        Assert.Equal(0, worker.Calls);
        Assert.Contains(body["meta"]!["warnings"]!.AsArray(), w => (string?)w?["details"]?["stage"] == "approval-precheck");
        Expect(body, "rejected-before-operation");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_failure_proven_absent_reports_write_failed_and_readback_done(string release)
    {
        using var worker = new Worker(release) { Reply = (_, _) => throw new WorkerOperationException("Import refused.", -32603,
            "rejected-before-operation", """{"phase":"import","verifiedAbsent":true,"mayHaveChanged":false,"exceptionType":"IOException"}""") };
        Expect(await Call(Tool(release, "ImportPlcBlock", worker), Import(worker)), "failed", write: "failed", readback: "done");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Import_unknown_reports_write_unknown_and_later_stages_not_done(string release)
    {
        using var worker = new Worker(release) { Reply = (_, _) => throw new WorkerOperationException("Reply lost.", -32603, "unknown") };
        Expect(await Call(Tool(release, "ImportPlcBlock", worker), Import(worker)), "unknown", write: "unknown");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Batch_import_partial_reports_write_partial(string release)
    {
        using var worker = new Worker(release);
        var input = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var (name, number) in new[] { ("First", 1), ("Second", 2) })
                File.WriteAllText(Path.Combine(input.FullName, name + ".xml"),
                    BatchImportTests.Xml(name, "FC", number, producer: release == "14sp1" ? "V14 SP1" : "V21"));
            worker.Reply = (_, args) => JsonSerializer.SerializeToNode(PlcBatchImportPolicy.Run(new PlcBatchImportRequest {
                Release = release, Project = worker.Project, Software = "PLC", Directory = input.FullName, DryRun = (bool)args["dryRun"]!,
                ExpectedProject = (string?)args["expectedProjectFile"] ?? "", Confirm = (bool?)args["confirm"] == true,
                ExpectedHash = (string?)args["expectedPlanHash"] ?? "", Order = args["importOrder"]!.AsArray().Select(x => (string)x!).ToArray()
            }, [], () => { }, (_, item) => item.Name == "Second"
                ? throw new PlcBatchImportKnownFailureException("Import refused.") {
                    Data = { ["verifiedAbsent"] = true, ["nativeMessage"] = "Import refused." } }
                : [item]));
            var tool = Tool(release, "ImportPlcBlocksFromDirectory", worker);
            var args = new JsonObject { ["softwarePath"] = "PLC", ["groupPath"] = "", ["dir"] = input.FullName };
            var preview = await Call(tool, args);
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            args["dryRun"] = false;
            args["confirm"] = true;
            args["expectedProjectFile"] = worker.Project;
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["importOrder"] = new JsonArray("First.xml", "Second.xml");
            Expect(await Call(tool, args), "partial", write: "partial");
        }
        finally { input.Delete(true); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_success_reports_compile_done_and_save_download_behavior_not_done(string release) => Compile(release, "Success", false);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_warning_state_reports_compile_done(string release) => Compile(release, "Warning", false);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_errors_report_compile_failed(string release) => Compile(release, "Error", false);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Compile_scope_mismatch_reports_compile_failed(string release) => Compile(release, "Success", true);

    private static async Task Compile(string release, string state, bool mismatch)
    {
        foreach (string name in new[] { "CompilePlcSoftware", "CompilePlcDiagnostics" })
        {
            using var worker = new Worker(release);
            worker.Reply = (op, args) => {
                var reply = CatalogWorkerReplies.Create(op, args, release, worker.Project)!;
                reply["State"] = state;
                reply["ErrorCount"] = state == "Error" ? 1 : 0;
                reply["WarningCount"] = state == "Warning" ? 1 : 0;
                if (mismatch) { reply["ScopeMismatch"] = true; reply["CompiledRoots"] = new JsonArray("OtherPLC"); }
                return reply;
            };
            var args = Apply(worker);
            args["softwarePath"] = "PLC";
            if (mismatch) { args["scope"] = "block"; args["scopePath"] = "Main"; }
            bool failed = mismatch || state == "Error";
            var body = await Call(Tool(release, name, worker), args);
            if (mismatch) Assert.Equal("compile-scope-mismatch", (string?)body["error"]?["details"]?["condition"]);
            Expect(body, failed ? "failed" : "succeeded", Outside, Outside, failed ? "failed" : "done");
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Save_reports_only_the_save_stage(string release)
    {
        using var worker = new Worker(release);
        Expect(await Call(Tool(release, "SaveProject", worker), Apply(worker)), "succeeded", Outside, Outside, Outside, "done", Outside, Outside);
    }

    [Fact]
    public Task Download_success_reports_download_done_and_readback_behavior_not_done() => Download("Success");

    [Fact]
    public Task Download_error_state_reports_download_failed() => Download("Error");

    [Fact]
    public Task Paged_download_includes_stages_within_the_final_text_budget() => Download("Success", paged: true);

    private static async Task Download(string state, bool paged = false)
    {
        using var targets = new OnlineTargetSettingsScope(null);
        using var worker = new Worker("21");
        var evidence = new JsonObject { ["mayHaveChanged"] = true, ["writeOutcomeKnown"] = true };
        if (paged) evidence["observations"] = new string('"', 24000);
        worker.Reply = (op, args) => op == "ReadState" ? CatalogWorkerReplies.Create(op, args, "21", worker.Project)
            : new JsonObject { ["Value"] = new JsonObject { ["Ok"] = state == "Success", ["State"] = state,
                ["Message"] = "Fixture download", ["Meta"] = evidence.DeepClone() } };
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21", worker: worker,
            approvalWait: (card, settings, _) => Task.FromResult(new ApprovalOutcome(card, !settings.Enabled, null)));
        using var session = fixture.EnterSession();
        var args = new JsonObject { ["softwarePath"] = "PLC", ["targetIpAddress"] = "192.0.2.10", ["pgPcInterface"] = "PLCSIM", ["dryRun"] = true };
        var preview = (await fixture.Call("DownloadPlc", args)).StructuredContent!;
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        args["dryRun"] = false;
        args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
        args["expectedProjectFile"] = worker.Project;
        var result = await fixture.Call("DownloadPlc", args);
        Expect(result.StructuredContent!, state == "Error" ? "failed" : "succeeded", Outside, Pending, Outside, Outside, state == "Error" ? "failed" : "done");
        if (paged)
        {
            Assert.Equal("GetExportContent", (string?)result.StructuredContent?["data"]?["continuation"]?["name"]);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
            Assert.True(text.Length <= 20000, $"Download page has {text.Length} characters.");
            Assert.True(JsonNode.DeepEquals(result.StructuredContent, JsonNode.Parse(text)));
            var page = result.StructuredContent!;
            var full = new System.Text.StringBuilder((string?)page["data"]!["text"]);
            string exportId = (string)page["data"]!["export"]!["id"]!;
            while ((int?)page["meta"]!["paging"]!["nextOffset"] is int offset)
            {
                Assert.Equal(full.Length, offset);
                page = (await fixture.Call("GetExportContent", new { exportId, offset, limit = 8000 })).StructuredContent!;
                Assert.True((bool?)page["ok"], page.ToJsonString());
                full.Append((string)page["data"]!["text"]!);
            }
            var parked = JsonNode.Parse(full.ToString())!;
            Assert.True(JsonNode.DeepEquals(result.StructuredContent!["meta"]!["stages"], parked["meta"]!["stages"]));
            var deliveredMeta = result.StructuredContent!["meta"]!.DeepClone();
            Assert.Null(parked["meta"]!["paging"]);
            deliveredMeta["paging"] = null;
            Assert.True(JsonNode.DeepEquals(parked["meta"], deliveredMeta), $"Parked {parked["meta"]}, delivered {deliveredMeta}");
        }
    }

    [Theory, InlineData("14sp1", true, false), InlineData("14sp1", true, true), InlineData("14sp1", false, false)]
    [InlineData("21", true, false), InlineData("21", true, true), InlineData("21", false, false)]
    public Task Repair_and_reimport_reports_write_and_compile_from_their_items(string release, bool compileAfter, bool errors)
        => Repair(release, compileAfter, errors);

    [Theory, InlineData("14sp1"), InlineData("21")]
    public Task Unknown_repair_retains_the_aggregate_for_GetCallResult_and_audit(string release) => Repair(release, true, false, lostCompile: true);

    [Fact]
    public void Unknown_repair_with_only_an_unsettled_record_reports_no_completed_stage()
    {
        using var worker = new Worker("21");
        using var context = Engine.EngineHostConfiguration.Enter(new Engine.EngineSessionContext(worker));
        const string id = "repair-summary";
        worker.Unsettled.Record(id, "RepairAndReimportPlcBlock", null, DateTimeOffset.UtcNow);
        var result = Host.GetCallResult(id);
        Expect(result.StructuredContent!, "unknown", write: "unknown");
        Assert.True(JsonNode.DeepEquals(result.StructuredContent, JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)));
    }

    private static async Task Repair(string release, bool compileAfter, bool errors, bool lostCompile = false)
    {
        const string name = "RepairAndReimportPlcBlock";
        using var worker = new Worker(release);
        worker.Reply = (op, args) => {
            if (lostCompile && op == "CompileSoftware" && (bool?)args["dryRun"] == false)
                throw new WorkerOperationException("Reply lost.", -32603, "unknown");
            var reply = CatalogWorkerReplies.Create(op, args, release, worker.Project);
            if (errors && op == "CompileSoftware" && (bool?)args["dryRun"] == false) { reply!["ErrorCount"] = 1; reply["State"] = "Error"; }
            return reply;
        };
        var before = ApprovalSettings.Load(ApprovalSettings.SettingsPath);
        try
        {
            new ApprovalSettings(false, 1).Save(ApprovalSettings.SettingsPath);
            using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker);
            using var session = fixture.EnterSession();
            var audit = new AuditLog(fixture.Root);
            using var auditScope = AuditInvocation.UseLog(audit);
            var args = new JsonObject { ["softwarePath"] = "PLC", ["importPath"] = CatalogExampleFiles.BlockXml, ["compileAfter"] = compileAfter };
            var preview = (await fixture.Call(name, args)).StructuredContent!;
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            Assert.False(preview["meta"]!.AsObject().ContainsKey("stages"));
            args["expectedPlanHash"] = (string?)preview["data"]?["planHash"];
            args["expectedProjectFile"] = worker.Project;
            args["dryRun"] = false;
            args["confirm"] = true;
            var body = (await fixture.Call(name, args)).StructuredContent!;
            if (lostCompile)
            {
                Expect(body, "unknown", write: "done", compile: "unknown");
                var retained = Host.GetCallResult((string)body["meta"]!["requestId"]!).StructuredContent!;
                Assert.Equal(name, (string?)retained["meta"]?["tool"]);
                Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], retained["meta"]!["stages"]), retained.ToJsonString());
                Assert.True(JsonNode.DeepEquals(body["data"]!["items"], retained["data"]!["items"]));
            }
            else Expect(body, errors ? "partial" : "succeeded", write: "done", compile: compileAfter ? errors ? "failed" : "done" : Pending);
            Assert.All(body["data"]!["items"]!.AsArray(), item => Assert.False(item!["result"]!["meta"]!.AsObject().ContainsKey("stages")));
            var end = Assert.Single(audit.Read().Where(row => row.Event == "end" && row.Tool == name && row.RequestId == (string?)body["meta"]!["requestId"]));
            Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], JsonNode.Parse(AuditLog.Canonical(end))!["stages"]));
            Assert.True(audit.Verify().Passed);
        }
        finally { before.Save(ApprovalSettings.SettingsPath); }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Stages_survive_approval_decoration_and_GetCallResult(string release)
    {
        using var worker = new Worker(release);
        using var context = Engine.EngineHostConfiguration.Enter(new Engine.EngineSessionContext(worker));
        string? granted = null;
        var tool = Tool(release, "ImportPlcBlock", worker, true, (card, _, _) => {
            granted = card.RequestId;
            return Task.FromResult(new ApprovalOutcome(card, false, null));
        });
        worker.Reply = (op, args) => (bool?)args["dryRun"] == true ? CatalogWorkerReplies.Create(op, args, release, worker.Project)
            : throw new WorkerOperationException("Reply lost.", -32603, "unknown");
        var body = await Call(tool, Import(worker));
        Assert.NotNull(granted);
        Assert.Equal(granted, (string?)body["meta"]?["requestId"]);
        Expect(body, "unknown", write: "unknown");
        var retained = Host.GetCallResult(granted!).StructuredContent!;
        Assert.True(JsonNode.DeepEquals(body["meta"]!["stages"], retained["meta"]!["stages"]));
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Stamping_is_idempotent_through_CallTool(string release)
    {
        using var worker = new Worker(release);
        var target = Tool(release, "SaveProject", worker);
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release, worker: worker, replacementTool: target);
        using var session = fixture.EnterSession();
        var direct = await fixture.Call("SaveProject", Apply(worker));
        var nested = await fixture.Call("CallTool", new { name = "SaveProject", arguments = Apply(worker) });
        Expect(nested.StructuredContent!, "succeeded", Outside, Outside, Outside, "done", Outside, Outside);
        Assert.True(JsonNode.DeepEquals(direct.StructuredContent!["meta"]!["stages"], nested.StructuredContent!["meta"]!["stages"]));
        Assert.Equal(2, worker.Writes);
    }
}
