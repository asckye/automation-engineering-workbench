using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4;
using TiaMcpServer.ModelContextProtocol;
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
        Assert.False(stages.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(Keys, stages.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        foreach (string name in Keys)
            Assert.Equal(States, stages.GetProperty("properties").GetProperty(name).GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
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

    [Fact]
    public void WriteStages_profiles_name_registered_tools()
    {
        Assert.Equal(10, WriteStages.Tools.Count());
        foreach (string name in WriteStages.Tools)
        {
            Assert.True(ToolExecution.Table.ContainsKey(name), name);
            Assert.Contains(ToolTaxonomy.OperationOf(name, null).Operation, new[] { "WRITE", "ONLINE-WRITE", "EXECUTE", "SESSION" });
        }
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
