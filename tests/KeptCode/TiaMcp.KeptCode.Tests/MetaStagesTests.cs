using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Engine.Tests.Shared;
using static TiaMcp.Core.Protocol.V4.StageState;
using Xunit;

namespace TiaMcp.Engine.Tests;

public sealed class MetaStagesTests
{
    private static readonly string[] States = ["done", "failed", "partial", "unknown", "not-done", "not-applicable"];
    private static readonly string[] Keys = ["write", "readback", "compile", "save", "download", "behavior"];

    [Fact]
    public void Stage_states_serialize_in_kebab_case()
    {
        var stages = new Stages(StageState.Done, StageState.Failed, StageState.Partial, StageState.Unknown, StageState.NotDone, StageState.NotApplicable);
        var json = V4Json.Serialize(stages);
        var obj = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(States, Keys.Select(k => (string?)obj[k]));
        Assert.Equal(json, V4Json.Serialize(V4Json.Deserialize<Stages>(json)));
        Assert.Throws<JsonException>(() => V4Json.Deserialize<StageState>("\"notDone\""));
        obj.Remove("behavior");
        Assert.Throws<JsonException>(() => V4Json.Deserialize<Stages>(obj.ToJsonString()));
    }

    [Fact]
    public void Meta_without_stages_is_byte_identical()
    {
        const string golden = "{\"schemaVersion\":4,\"ok\":false,\"data\":null,\"error\":{\"code\":\"PROJECT_NOT_BOUND\","
            + "\"message\":\"No project is bound.\",\"details\":{}},\"meta\":{\"timestamp\":\"2026-10-03T00:00:00.0000000Z\","
            + "\"releaseKey\":\"21\",\"tool\":\"GetPlcBlockInfo\",\"requestId\":\"request-1\",\"outcome\":\"rejected-before-operation\","
            + "\"execution\":\"not-started\",\"behaviorPolicy\":\"not-applicable\",\"completeness\":\"none\",\"paging\":null,\"warnings\":[]}}";
        var read = V4Json.Deserialize<Envelope>(golden);
        Assert.Null(read.Meta.Stages);
        Assert.Equal(Encoding.UTF8.GetBytes(golden), V4Json.SerializeUtf8(read));
    }

    [Fact]
    public void Meta_schema_declares_stages_as_an_optional_closed_object()
    {
        var meta = EnvelopeSchema.Value.GetProperty("properties").GetProperty("meta");
        Assert.DoesNotContain(meta.GetProperty("required").EnumerateArray(), item => item.GetString() == "stages");
        var stages = meta.GetProperty("properties").GetProperty("stages");
        Assert.Equal("object", stages.GetProperty("type").GetString());
        Assert.Equal(Keys, stages.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(Keys, stages.GetProperty("propertyNames").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(States, stages.GetProperty("additionalProperties").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public void Compact_stages_schema_accepts_the_same_instances_as_the_per_stage_schema()
    {
        var previous = new InputSchema(JsonSerializer.SerializeToElement(new {
            type = "object", required = Keys, properties = Keys.ToDictionary(key => key, _ => new { @enum = States }),
            additionalProperties = false }));
        var current = new InputSchema(EnvelopeSchema.Value.GetProperty("properties").GetProperty("meta").GetProperty("properties").GetProperty("stages"));
        void Check(object? instance, bool valid)
        {
            var value = JsonSerializer.SerializeToElement(instance);
            Assert.Equal(valid, previous.Validate(value, "stages") == null);
            Assert.Equal(valid, current.Validate(value, "stages") == null);
        }

        var stages = new JsonObject();
        for (int i = 0; i < Keys.Length; i++) stages[Keys[i]] = States[i];
        Check(stages, true);
        foreach (string key in Keys)
        {
            stages.Remove(key);
            Check(stages, false);
            stages[key] = "Done";
            Check(stages, false);
            stages[key] = 1;
            Check(stages, false);
            foreach (string state in States)
            {
                stages[key] = state;
                Check(stages, true);
            }
        }
        stages["extra"] = "done";
        Check(stages, false);
        Check(null, false);
        Check(new JsonArray(), false);
    }

    private static Meta Metadata(Outcome outcome, Execution execution, StageState write) => new(DateTimeOffset.UtcNow, "21", "ImportPlcBlock", "fixture",
        outcome, execution, BehaviorPolicy.NotApplicable, Completeness.Complete, null, [],
        stages: new Stages(write, StageState.NotDone, StageState.NotDone, StageState.NotDone, StageState.NotDone, StageState.NotDone));

    [Fact]
    public void Rejected_outcome_refuses_a_started_stage()
        => Assert.Throws<ArgumentException>(() => Metadata(Outcome.RejectedBeforeOperation, Execution.NotStarted, StageState.Done));

    [Theory, InlineData(StageState.Failed), InlineData(StageState.Partial), InlineData(StageState.Unknown)]
    public void Succeeded_outcome_refuses_failed_partial_or_unknown(StageState write)
        => Assert.Throws<ArgumentException>(() => Metadata(Outcome.Succeeded, Execution.Completed, write));

    [Fact]
    public void Unknown_outcome_requires_an_unknown_stage()
        => Assert.Throws<ArgumentException>(() => Metadata(Outcome.Unknown, Execution.Unknown, StageState.NotDone));

    [Fact]
    public void In_progress_refuses_stages()
        => Assert.Throws<ArgumentException>(() => Metadata(Outcome.InProgress, Execution.Unknown, StageState.Unknown));

    [Fact]
    public void Decorate_add_warning_and_disclose_keep_stages()
    {
        var meta = Metadata(Outcome.Succeeded, Execution.Completed, StageState.Done);
        var body = JsonNode.Parse(V4Json.Serialize(Envelope.Create(new { }, null, meta)))!;
        var decorated = EnvelopeMutation.Decorate(body, true, "granted");
        var warned = EnvelopeMutation.AddWarning(decorated, new Warning(WarningCode.NativeWarning, "Fixture warning.", new Dictionary<string, JsonElement>()));
        var disclosed = BehaviorCapabilities.Disclose(V4Json.Deserialize<Envelope>(warned.ToJsonString()), currentTarget: true);
        Assert.Equal(BehaviorPolicy.Current, disclosed.Meta.BehaviorPolicy);
        Assert.Equal("granted", disclosed.Meta.RequestId);
        Assert.Equal(V4Json.Serialize(meta.Stages), V4Json.Serialize(disclosed.Meta.Stages));
        Assert.Same(warned, EnvelopeMutation.WithStages(warned, meta.Stages!));
    }

    [Fact]
    public void Precheck_drops_stages_with_the_outcome_it_replaces()
    {
        var meta = Metadata(Outcome.Failed, Execution.Completed, StageState.Failed);
        var body = JsonNode.Parse(V4Json.Serialize(Envelope.Create<object?>(null,
            new Error("Refused.", new PreconditionFailedDetails("fixture", null)), meta)))!;
        var marked = EnvelopeMutation.Precheck(body, "precheck");
        Assert.Equal("rejected-before-operation", (string?)marked["meta"]?["outcome"]);
        Assert.False(marked["meta"]!.AsObject().ContainsKey("stages"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Approval_precheck_preserves_uncertain_preview_evidence(bool partial)
    {
        var meta = Metadata(partial ? Outcome.Partial : Outcome.Unknown, partial ? Execution.Partial : Execution.Unknown, partial ? Partial : Unknown);
        var error = new Error("The preview could not finish.", partial ? new PartialFailureDetails(1, 1, 0)
            : new OutcomeUnknownDetails("preview", new Dictionary<string, JsonElement>()));
        var preview = JsonNode.Parse(V4Json.Serialize(Envelope.Create(new { preview = true }, error, meta)))!;
        var refusal = TiaOpenness.Shared.ApprovalPrecheck.Mark(preview, "write-request");
        var result = V4Json.Deserialize<Envelope>(refusal.ToJsonString());
        Assert.Equal(meta.Outcome, result.Meta.Outcome);
        Assert.Equal(meta.Execution, result.Meta.Execution);
        Assert.True(JsonNode.DeepEquals(preview["meta"]!["stages"], refusal["meta"]!["stages"]));
        Assert.True(JsonNode.DeepEquals(preview["error"], refusal["error"]));
        Assert.True(JsonNode.DeepEquals(preview["data"], refusal["data"]));
        var warning = Assert.Single(result.Meta.Warnings);
        Assert.Equal(WarningCode.ApprovalPrecheckRefused, warning.Code);
        Assert.Equal("approval-precheck", Assert.Single(warning.Details).Value.GetString());
    }

    [Fact]
    public void WriteStages_profiles_name_registered_tools()
    {
        var catalog = JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "manifest", "tools-list.json")))!
            ["tools"]!.AsArray().ToDictionary(row => (string)row!["name"]!, row => (string)row!["operation"]!);
        Assert.Equal(206, WriteStages.Tools.Count());
        foreach (string name in WriteStages.Tools)
        {
            Assert.True(catalog.ContainsKey(name), name);
            Assert.Contains(catalog[name], new[] { "WRITE", "ONLINE-WRITE", "EXECUTE", "FILE", "SESSION" });
        }
    }

    // RuntimeChannelTools.cs:191-198 and 374-379: per-variable comparisons and operating-mode polling.
    [Theory]
    [InlineData("WritePlcWebVars", """{"items":[{"verified":true},{"verified":true}]}""", "succeeded", Done, Done)]
    [InlineData("WriteUnifiedRuntimeTags", """{"items":[{"verified":true},{"verified":false}]}""", "partial", Partial, NotDone)]
    [InlineData("WritePlcSimAdvancedTags", """{"items":[]}""", "succeeded", Done, NotDone)]
    [InlineData("WritePlcWebVars", """{"readbackFailed":true,"items":[{"verified":true}]}""", "succeeded", Done, NotDone)]
    [InlineData("SetPlcWebOperatingMode", """{"verified":true}""", "succeeded", Done, Done)]
    public void Online_write_reports_readback_from_every_verified_item(string tool, string data, string outcome, StageState write, StageState readback)
        => Expect(StagesFor(tool, outcome, outcome == "partial" ? "partial" : "completed", JsonNode.Parse(data)!.AsObject()),
            write, readback, NotApplicable, NotApplicable, NotApplicable, NotDone);

    // OnlineDataAdapter.cs:69,97-117: the action determines whether the snapshot or CPU values are modified.
    [Theory]
    [InlineData("createSnapshot", "completed", true)]
    [InlineData("loadSnapshotAsActualValues", "completed", true)]
    // Regression guards for file output, a read, and an exception without action evidence.
    [InlineData("exportSnapshot", "completed", false)]
    [InlineData("read", "read-only", false)]
    [InlineData(null, "unknown", false)]
    public void Data_block_snapshot_shape_follows_the_action(string? action, string execution, bool present)
    {
        var data = action == null ? null : new JsonObject { ["evidence"] = new JsonObject { ["action"] = action, ["readbackVerified"] = false } };
        var stages = StagesFor("ManagePlcDataBlockSnapshot", action == null ? "unknown" : "succeeded", execution, data);
        if (!present) Assert.Null(stages);
        else if (action == "createSnapshot") Expect(stages, Done, NotDone, NotApplicable, NotDone, NotApplicable, NotApplicable);
        else Expect(stages, Done, NotDone, NotApplicable, NotApplicable, NotApplicable, NotDone);
    }

    // PlcWatchTables.cs:332-335 compares the re-imported row.
    [Theory, InlineData(true, false, Done), InlineData(false, false, NotDone), InlineData(true, true, NotDone)]
    public void Watch_table_value_readback_uses_readbackVerified(bool matches, bool failed, StageState readback)
    {
        var evidence = new JsonObject { ["readbackVerified"] = matches, ["readbackFailed"] = failed };
        Expect(StagesFor("SetPlcWatchTableModifyValue", data: new JsonObject { ["evidence"] = evidence }),
            Done, readback, NotApplicable, NotDone, NotApplicable, NotApplicable);
    }

    // OnlineDownloadAdapter.Upload.cs:136-139 checks the uploaded device in the project.
    [Theory, InlineData(true, "PLC", Done), InlineData(false, "PLC", NotDone), InlineData(true, "", NotDone), InlineData(true, null, NotDone)]
    public void Station_upload_readback_requires_the_uploaded_station(bool success, string? station, StageState readback)
        => Expect(StagesFor("UploadStationFromPlc", data: new JsonObject { ["operationSuccess"] = success, ["uploadedStation"] = station }),
            Done, readback, NotApplicable, NotDone, NotApplicable, NotApplicable);

    // ProjectMultiuserAdapter.cs:74,166: disconnect checks absence, commit has no readback.
    [Theory, InlineData("disconnectServer", Done), InlineData("commit", NotDone)]
    [InlineData("read", null)] // Regression guard for the read-only form.
    public void Multiuser_commit_and_disconnect_report_the_write_only_shape(string action, StageState? readback)
    {
        var data = new JsonObject { ["action"] = action };
        if (action == "disconnectServer") data["verifiedAbsent"] = true;
        var stages = StagesFor("ManageMultiuserSession", execution: action == "read" ? "read-only" : "completed", data: data);
        if (readback == null) Assert.Null(stages);
        else Expect(stages, Done, readback.Value, NotApplicable, NotApplicable, NotApplicable, NotApplicable);
    }

    // FoundationV4Result.cs:285-288 maps project creation without file or save proof.
    [Theory, InlineData("succeeded", Done), InlineData("unknown", Unknown)]
    public void Create_project_reports_project_data_shape(string outcome, StageState write)
        => Expect(StagesFor("CreateProject", outcome, outcome == "unknown" ? "unknown" : "completed"),
            write, NotDone, NotApplicable, NotDone, NotApplicable, NotApplicable);

    [Theory]
    [InlineData("succeeded", "succeeded", "succeeded", "succeeded", "succeeded", null, Done, Done, Done)]
    [InlineData("partial", "succeeded", "failed", "NOT_EXECUTED", "cancelled", null, Partial, NotDone, NotDone)]
    [InlineData("failed", "effect-diverged", "diverged", "failed", null, null, Failed, Failed, NotDone)]
    [InlineData("unknown", "succeeded", "unknown", null, null, null, Unknown, NotDone, NotDone)]
    [InlineData("partial", "partial", null, null, null, null, Partial, NotDone, NotDone)]
    [InlineData("partial", "read-failed", null, null, null, "read-only", NotDone, NotDone, NotDone)]
    [InlineData("partial", "read-failed", null, null, null, "not-started", NotDone, NotDone, NotDone)]
    [InlineData("partial", "read-failed", null, null, null, "completed", Unknown, NotDone, NotDone)]
    [InlineData("partial", "read-failed", null, null, null, "unknown", Unknown, NotDone, NotDone)]
    [InlineData("partial", "read-failed", null, null, null, null, Unknown, NotDone, NotDone)]
    [InlineData("partial", "succeeded", "NOT_EXECUTED", null, null, null, Partial, NotDone, NotDone)]
    [InlineData("succeeded", "partial", null, "failed", "unknown", null, NotDone, NotDone, NotDone)]
    [InlineData("rejected-before-operation", "rejected-before-operation", null, null, null, null, NotDone, NotDone, NotDone)]
    // Regression guard for a zero-step read-only run.
    [InlineData("succeeded", null, null, null, null, null, null, NotDone, NotDone)]
    public void Generation_aggregates_steps_by_tool(string outcome, string? first, string? second, string? compiler,
        string? saver, string? childExecution, StageState? write, StageState compile, StageState save)
    {
        var steps = new JsonArray();
        void Add(string tool, string? status, string? child = null)
        {
            if (status != null) steps.Add(new JsonObject { ["tool"] = tool, ["status"] = status,
                ["result"] = child == null ? null : new JsonObject { ["meta"] = new JsonObject { ["execution"] = child } } });
        }
        Add("CreateProject", first, childExecution);
        Add("ImportPlcExternalSource", second);
        Add("CompilePlcDiagnostics", compiler);
        Add("SaveProject", saver);
        if (steps.Count > 0)
        {
            Add("ArchiveSavedProject", "failed");
            Add("PublishGenerationRecord", "unknown");
        }
        var execution = outcome switch { "partial" or "unknown" => outcome, "rejected-before-operation" => "not-started",
            _ => steps.Count > 0 ? "completed" : "read-only" };
        var stages = StagesFor("ApplyGenerationPlan", outcome, execution, new JsonObject { ["steps"] = steps });
        if (write.HasValue) Expect(stages, write.Value, compile: compile, save: save);
        else Assert.Null(stages);
    }

    [Theory]
    [InlineData("ok", "ok", "ok", "succeeded", Done, Done, Done)]
    [InlineData("ok", "failed", "skipped", "unknown", Done, Unknown, NotDone)]
    [InlineData("failed", "skipped", "failed", "unknown", Unknown, NotDone, Unknown)]
    [InlineData("skipped", null, null, "succeeded", NotDone, NotDone, NotDone)]
    [InlineData(null, null, null, "unknown", Unknown, NotDone, NotDone)]
    public void Scaffold_maps_compile_and_save_rows(string? create, string? compiler, string? saver, string outcome,
        StageState write, StageState compile, StageState save)
    {
        var steps = new JsonArray();
        foreach (var (step, status) in new[] { ("createProject", create), ("compile", compiler), ("save", saver) })
            if (status != null) steps.Add(new JsonObject { ["step"] = step, ["status"] = status });
        var data = create == null ? null : new JsonObject { ["steps"] = steps };
        Expect(StagesFor("BuildProjectScaffold", outcome, outcome == "unknown" ? "unknown" : "completed", data), write, compile: compile, save: save);
    }

    [Theory, InlineData("""{"compile":{"state":"Error"},"failed":[]}"""), InlineData("""{"compile":{"state":"Error"}}""")]
    public void Build_import_partial_from_compile_reports_write_done_compile_failed(string json)
        => Expect(StagesFor("BuildAndImportPlcArtifact", "partial", "partial", JsonNode.Parse(json)!.AsObject()), Done, compile: Failed);

    [Fact]
    public void Build_import_accepts_the_compiler_success_state_case_insensitively()
        => Expect(StagesFor("BuildAndImportPlcArtifact", data: JsonNode.Parse("""{"compile":{"state":"success"}}""")!.AsObject()), Done, compile: Done);

    [Fact]
    public void Build_import_item_failure_reports_write_partial()
        => Expect(StagesFor("BuildAndImportPlcArtifact", "partial", "partial", JsonNode.Parse("""{"failed":[{"path":"PLC"}]}""")!.AsObject()), Partial);

    [Theory]
    [InlineData("succeeded", true, true, true, "Success", 0, true, false, Done, Done, Done)]
    [InlineData("succeeded", true, false, false, null, 0, false, true, Done, NotDone, NotDone)]
    [InlineData("failed", true, true, true, "Error", 0, false, false, Done, NotDone, Failed)]
    [InlineData("failed", true, true, true, "Warning", 1, false, false, Done, NotDone, Failed)]
    [InlineData("failed", true, true, true, "Success", 0, false, false, Failed, NotDone, Done)]
    [InlineData("unknown", true, true, false, null, 0, false, false, Done, NotDone, Unknown)]
    [InlineData("unknown", false, true, false, null, 0, false, false, Unknown, NotDone, NotDone)]
    public void Verified_import_reports_each_returned_step(string outcome, bool imported, bool requested, bool returned, string? state,
        int errors, bool verified, bool readbackFailed, StageState write, StageState readback, StageState compile)
    {
        var evidence = new JsonObject { ["importReturned"] = imported, ["compileRequested"] = requested, ["compileReturned"] = returned,
            ["compileState"] = state, ["compileErrorCount"] = errors, ["verificationSuccess"] = verified, ["readbackFailed"] = readbackFailed };
        Expect(StagesFor("ImportPlcBlockVerified", outcome, outcome == "unknown" ? "unknown" : "completed",
            new JsonObject { ["evidence"] = evidence }), write, readback, compile);
    }

    [Theory]
    [InlineData(Outcome.RejectedBeforeOperation, Execution.NotStarted, "ok", "ok", NotDone, NotDone)]
    [InlineData(Outcome.Succeeded, Execution.Completed, "ok", "failed", Done, NotDone)]
    [InlineData(Outcome.Unknown, Execution.Unknown, "ok", "skipped", Unknown, NotDone)]
    public void Consistent_guard_never_yields_an_invalid_stage_set(Outcome outcome, Execution execution, string create, string compiler,
        StageState write, StageState compile)
    {
        Error? error = outcome switch {
            Outcome.RejectedBeforeOperation => new Error("Missing target.", new PreconditionFailedDetails("target", null)),
            Outcome.Unknown => new Error("Unknown outcome.", new OutcomeUnknownDetails("scaffold", new Dictionary<string, JsonElement>())),
            _ => null
        };
        var data = new { steps = new[] { new { step = "createProject", status = create }, new { step = "compile", status = compiler } } };
        var meta = new Meta(DateTimeOffset.UtcNow, "21", "BuildProjectScaffold", "fixture", outcome, execution,
            BehaviorPolicy.NotApplicable, outcome == Outcome.Unknown ? Completeness.Unknown : Completeness.Complete, null, []);
        var body = JsonNode.Parse(V4Json.Serialize(Envelope.Create(data, error, meta)))!.AsObject();
        Expect(V4Json.Deserialize<Envelope>(WriteStages.Stamp(body).ToJsonString()).Meta.Stages, write, compile: compile);
    }

    private static Stages? StagesFor(string tool, string outcome = "succeeded", string execution = "completed", JsonObject? data = null)
        => WriteStages.For(tool, new JsonObject {
            ["meta"] = new JsonObject { ["tool"] = tool, ["outcome"] = outcome, ["execution"] = execution }, ["data"] = data
        });

    private static void Expect(Stages? stages, StageState write = NotDone, StageState readback = NotDone,
        StageState compile = NotDone, StageState save = NotDone, StageState download = NotDone, StageState behavior = NotDone)
    {
        Assert.NotNull(stages);
        Assert.Equal(new[] { write, readback, compile, save, download, behavior },
            new[] { stages.Write, stages.Readback, stages.Compile, stages.Save, stages.Download, stages.Behavior });
    }

    [Fact]
    public void Engineering_success_reports_write_done_and_later_stages_not_done() => Expect(StagesFor("CreatePlcTag"), Done);

    [Fact]
    public void ProjectData_reports_compile_download_behavior_not_applicable()
        => Expect(StagesFor("ManageProjectCompilationSettings"), Done, NotDone, NotApplicable, NotDone, NotApplicable, NotApplicable);

    [Fact]
    public void WriteOnly_reports_only_the_write_stage()
        => Expect(StagesFor("ManageSafetyGlobalSettings"), Done, NotDone, NotApplicable, NotApplicable, NotApplicable, NotApplicable);

    [Fact]
    public void CompileDevice_errors_report_compile_failed()
        => Expect(StagesFor("CompileDevice", "failed"), NotApplicable, NotApplicable, Failed);

    [Fact]
    public void SaveProjectCopy_reports_only_the_save_stage()
        => Expect(StagesFor("SaveProjectCopy"), NotApplicable, NotApplicable, NotApplicable, Done, NotApplicable, NotApplicable);

    [Theory]
    [InlineData("{\"verified\":true}", Done)]
    [InlineData("{\"verifiedAbsent\":true}", Done)]
    [InlineData("{\"evidence\":{\"verified\":true}}", Done)]
    [InlineData("{\"evidence\":{\"verifiedAbsent\":true}}", Done)]
    [InlineData("{}", NotDone)]
    [InlineData("{\"verified\":false}", NotDone)]
    [InlineData("{\"verified\":true,\"verifiedAbsent\":false}", NotDone)]
    [InlineData("{\"verified\":false,\"verifiedAbsent\":true}", NotDone)]
    [InlineData("{\"verified\":\"true\"}", NotDone)]
    [InlineData("{\"verified\":true,\"evidence\":{}}", NotDone)]
    [InlineData("{\"evidence\":{\"after\":{\"verifiedAbsent\":true}}}", NotDone)]
    public void Readback_is_done_only_on_positive_verification(string json, StageState expected)
        => Expect(StagesFor("ManageHardwareObject", data: JsonNode.Parse(json)!.AsObject()), Done, expected);

    [Theory, InlineData(true, Done), InlineData(false, NotDone)]
    public void Unified_readback_rows_all_verified_report_readback_done(bool lastVerified, StageState expected)
    {
        var rows = new JsonArray(new JsonObject { ["property"] = "Left", ["requested"] = 8, ["readback"] = 8, ["verified"] = true },
            new JsonObject { ["property"] = "Top", ["requested"] = 12, ["readback"] = lastVerified ? 12 : 8, ["verified"] = lastVerified });
        var data = new JsonObject { ["evidence"] = new JsonObject { ["writeResults"] = rows } };
        Expect(StagesFor("ApplyUnifiedHmiScreenDesign", data: data), Done, expected);
    }

    [Fact]
    public void Binding_verified_reports_readback_done()
        => Expect(StagesFor("EnsureUnifiedHmiTag", data: new JsonObject { ["bindingVerified"] = true }), Done, Done);

    [Fact]
    public void Negative_binding_overrides_verified_write_rows()
        => Expect(StagesFor("EnsureUnifiedHmiTag", data: JsonNode.Parse("""{"bindingVerified":false,"writeResults":[{"verified":true}]}""")!.AsObject()), Done);

    [Theory, InlineData(true, Done), InlineData(false, NotDone)]
    public void Verification_success_reports_readback_done(bool imported, StageState expected)
    {
        // UnifiedGlobalScriptEdit also sets verificationSuccess from the original export when the script is unchanged.
        var data = new JsonObject { ["importAttempted"] = imported, ["verificationSuccess"] = true };
        Expect(StagesFor("SetUnifiedGlobalScript", data: data), Done, expected);
    }

    [Theory]
    [InlineData("""{"writeResults":[{"verified":false}]}""")]
    [InlineData("""{"writeResults":[{}]}""")]
    [InlineData("""{"writeResults":["Connection=PLC"]}""")]
    [InlineData("""{"writeResults":[]}""")]
    [InlineData("""{"writeResults":null}""")]
    [InlineData("""{"verificationSuccess":false}""")]
    [InlineData("""{"verifiedAbsent":false,"writeResults":[{"verified":true}]}""")]
    public void Negative_indicator_forces_readback_not_done(string json)
    {
        var data = JsonNode.Parse(json)!.AsObject();
        data["bindingVerified"] = true;
        Expect(StagesFor("EnsureUnifiedHmiTag", data: data), Done);
    }

    [Theory]
    [InlineData("ManageNetworkDomain", "verifiedAbsent")]
    [InlineData("ManageCommunicationConnection", "verifiedAbsent")]
    [InlineData("ManageHardwareObject", "verified")]
    public void Failed_readback_overrides_a_positive_indicator(string tool, string flag)
    {
        var evidence = new JsonObject { [flag] = true, ["writeReturned"] = true, ["readbackFailed"] = true, ["phase"] = "countAfter" };
        var warning = HostBehavior.ReadbackWarning(evidence, Outcome.Succeeded)!;
        var meta = new Meta(DateTimeOffset.UtcNow, "21", tool, "fixture", Outcome.Succeeded, Execution.Completed,
            BehaviorPolicy.NotApplicable, Completeness.Partial, null, [warning]);
        var data = tool == "ManageHardwareObject" ? new JsonObject { ["evidence"] = evidence } : evidence;
        var body = JsonNode.Parse(V4Json.Serialize(Envelope.Create(data, null, meta)))!.AsObject();
        var stamped = V4Json.Deserialize<Envelope>(WriteStages.Stamp(body).ToJsonString());
        Expect(stamped.Meta.Stages, Done);
        Assert.Equal("readback-failed", Assert.Single(stamped.Meta.Warnings).Details["reason"].GetString());
    }

    [Theory, InlineData("ImportHmiScreensFromDirectory"), InlineData("ImportHmiTagTablesFromDirectory")]
    public void Hmi_directory_import_partial_reports_write_partial(string tool)
    {
        Meta MetaFor(Outcome outcome, Execution execution, Completeness completeness) =>
            new(DateTimeOffset.UtcNow, "21", tool, "fixture", outcome, execution, BehaviorPolicy.NotApplicable, completeness, null, []);
        var success = Envelope.Create(new { evidence = new { success = true } }, null, MetaFor(Outcome.Succeeded, Execution.Completed, Completeness.Complete));
        var refused = Envelope.Create<object?>(null, new Error("Missing target.", new PreconditionFailedDetails("target", null)),
            MetaFor(Outcome.RejectedBeforeOperation, Execution.NotStarted, Completeness.None));
        var items = new[] { new BatchItem(0, "A.xml", success), new BatchItem(1, "B.xml", refused) };
        var batch = V4Json.Batch(new BatchData(items), new Error("One import failed.", new PartialFailureDetails(1, 1, 0)),
            MetaFor(Outcome.Partial, Execution.Partial, Completeness.Partial));
        var original = JsonNode.Parse(V4Json.Serialize(batch))!.AsObject();
        var children = original["data"]!["items"]!.DeepClone();
        var body = WriteStages.Stamp(original);
        Expect(V4Json.Deserialize<Envelope>(body.ToJsonString()).Meta.Stages, Partial);
        Assert.True(JsonNode.DeepEquals(children, body["data"]!["items"]));
        Assert.All(body["data"]!["items"]!.AsArray(), row => Assert.False(row!["result"]!["meta"]!.AsObject().ContainsKey("stages")));
    }

    [Theory]
    [InlineData("ManageSivarcScreenLayout"), InlineData("ManageClassicHmiCycle"), InlineData("ManageClassicHmiScript")]
    [InlineData("ManageClassicHmiScreenObject"), InlineData("ManageClassicHmiGraphic"), InlineData("ManageClassicHmiTextGraphicList")]
    [InlineData("ExchangeUnifiedScriptModules"), InlineData("ExchangeUnifiedTags")]
    public void Hmi_exchange_profiles_distinguish_import_from_export(string tool)
    {
        Assert.Null(StagesFor(tool, data: new JsonObject { ["action"] = "export" }));
        Expect(StagesFor(tool, data: new JsonObject { ["action"] = "import" }), Done);
    }

    [Theory, InlineData("CreateLibraryMasterCopy"), InlineData("ImportLibraryTypeDocuments"), InlineData("ManageLibraryFolder")]
    public void Library_content_changes_report_project_data_stages(string tool)
        => Expect(StagesFor(tool), Done, NotDone, NotApplicable, NotDone, NotApplicable, NotApplicable);

    [Fact]
    public void Hmi_compile_reports_the_compiler_stages() => Expect(StagesFor("CompileHmiDiagnostics"), NotApplicable, NotApplicable, Done);

    [Fact]
    public void Already_matching_io_address_has_no_post_write_readback()
    {
        // HardwareAddressing.SetHardwareIoAddress can return the original observation as both before and after.
        var evidence = new JsonObject { ["dryRun"] = false, ["success"] = true, ["mayHaveChanged"] = true, ["writeOutcomeUnknown"] = false,
            ["ioType"] = "Input", ["requestedStartAddress"] = 12, ["beforeStartAddress"] = 12, ["afterStartAddress"] = 12,
            ["postStateKnown"] = true, ["verified"] = true };
        Expect(StagesFor("SetDeviceItemIoAddress", data: new JsonObject { ["evidence"] = evidence }), Done);
    }

    [Fact]
    public void Readback_failed_warning_keeps_readback_not_done()
    {
        var evidence = new JsonObject { ["readbackFailed"] = true, ["writeReturned"] = true };
        var warning = HostBehavior.ReadbackWarning(evidence, Outcome.Succeeded)!;
        var meta = new Meta(DateTimeOffset.UtcNow, "21", "ManageNetworkDomain", "fixture", Outcome.Succeeded, Execution.Completed,
            BehaviorPolicy.Current, Completeness.Partial, null,
            [new Warning(WarningCode.UnverifiedBehavior, "Current native policy.", new Dictionary<string, JsonElement>()), warning]);
        var body = JsonNode.Parse(V4Json.Serialize(Envelope.Create(new { evidence }, null, meta)))!.AsObject();
        var stamped = V4Json.Deserialize<Envelope>(WriteStages.Stamp(body).ToJsonString());
        Expect(stamped.Meta.Stages, Done);
        Assert.Equal("readback-failed", Assert.Single(stamped.Meta.Warnings, w => w.Code == WarningCode.IncompleteData).Details["reason"].GetString());
    }

    [Fact]
    public void Rejected_engineering_write_reports_every_stage_not_done_or_not_applicable()
        => Expect(StagesFor("DeletePlcBlock", "rejected-before-operation", "not-started", new JsonObject { ["verifiedAbsent"] = true }));

    [Fact]
    public void Unknown_engineering_write_reports_write_unknown() => Expect(StagesFor("DeletePlcBlock", "unknown", "unknown"), Unknown);

    [Fact]
    public void Partial_manifest_import_reports_write_partial() => Expect(StagesFor("ImportPlcBlocksDocuments", "partial", "partial"), Partial);

    [Theory]
    [InlineData("succeeded", "completed", true)]
    // Read-only outcomes already omitted stages before this tool had a profile.
    [InlineData("succeeded", "read-only", false)]
    [InlineData("read-failed", "read-only", false)]
    public void Read_only_execution_has_no_stages(string outcome, string execution, bool present)
        => Assert.Equal(present, StagesFor("ManagePlcSoftwareUnit", outcome, execution) != null);

    [Theory]
    [InlineData("import", true)]
    // Regression guard for a file export on the same completed tool.
    [InlineData("export", false)]
    public void File_only_action_has_no_stages(string action, bool present)
    {
        var data = new JsonObject { ["evidence"] = new JsonObject { ["action"] = action } };
        Assert.Equal(present, StagesFor("ExchangePlcAlarmTextLists", data: data) != null);
    }

    [Theory]
    [InlineData("ExchangeCfcCharts", "selectiveExport", "import")]
    [InlineData("ExchangeCfcCharts", "exportInstructionData", "import")]
    [InlineData("ManagePlcSupervision", "exportSettings", "importSettings")]
    [InlineData("ManageSafetyActivationTest", "generateReport", "create")]
    [InlineData("ManageDriveSafetyAcceptanceTest", "createProtocol", "setActive")]
    [InlineData("ManageSinumerikArchive", "fAddressArchive", "retrieve")]
    [InlineData("ManageTeamcenterDataset", "download", "checkout")]
    public void Mixed_tools_distinguish_file_actions_from_changes(string tool, string fileAction, string writeAction)
    {
        Assert.NotNull(StagesFor(tool, data: new JsonObject { ["action"] = writeAction }));
        Assert.Null(StagesFor(tool, data: new JsonObject { ["action"] = fileAction }));
    }

    [Fact]
    public void Unknown_repair_with_only_confirmed_child_evidence_keeps_the_batch_uncertainty()
    {
        const string name = "RepairAndReimportPlcBlock";
        var body = JsonNode.Parse("""
            {"meta":{"tool":"RepairAndReimportPlcBlock","outcome":"unknown"},"data":{"items":[
              {"tool":"ImportPlcBlock","status":"completed","result":{"meta":{"outcome":"succeeded"}}},
              {"tool":"CompilePlcDiagnostics","status":"not-started"}]}}
            """)!.AsObject();
        var stages = WriteStages.For(name, body)!;
        Assert.Equal(StageState.Unknown, stages.Write);
        Assert.Equal(StageState.NotDone, stages.Compile);
        body["meta"]!["outcome"] = "in-progress";
        Assert.Null(WriteStages.For(name, body));
    }
}
