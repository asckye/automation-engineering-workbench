extern alias adaptertests;
extern alias toolpipeline;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol;
using Xunit;

public sealed class WriteStagesContractTests
{
    public static TheoryData<bool, bool?> Verification => new() {
        { true, true }, { true, null },
        // ManageHardwareObject, ManageNetworkDomain and ExchangeTestSuiteCase preview a write action. The other tools use a read action.
        { false, null }
    };

    private static void Check(string tool, JsonObject evidence, string flag, bool writes, bool? verified, bool nested,
        Func<Host.ResponseMessage, CallToolResult> map)
    {
        using var scope = Host.HardwareContract.UseRelease("21");
        if (verified.HasValue) evidence[flag] = verified.Value;
        var body = map(new Host.ResponseMessage { Message = "Fixture", Meta = evidence }).StructuredContent!.AsObject();
        Assert.Equal("succeeded", (string?)body["meta"]!["outcome"]);
        Assert.Equal(writes ? "completed" : "read-only", (string?)body["meta"]!["execution"]);
        var data = body["data"]!.AsObject();
        Assert.Equal(verified, (bool?)(nested ? data["evidence"] : data)![flag]);
        var stages = WriteStages.For(tool, body);
        if (writes)
        {
            Assert.NotNull(stages);
            Assert.Equal(StageState.Done, stages.Write);
            Assert.Equal(verified == true ? StageState.Done : StageState.NotDone, stages.Readback);
        }
        else Assert.Null(stages);
    }

    [Theory, MemberData(nameof(Verification))]
    public void Plc_table_entries(bool writes, bool? verified)
    {
        // PlcWatchTables.cs:547-563, watch-table removal and fresh lookup.
        const string tool = "ManagePlcTableEntries";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = writes ? "deleteTable" : "read",
            ["dryRun"] = false, ["mayHaveChanged"] = writes, ["apiCallSuccess"] = true };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.PlcToolContract.Map(tool, r, writes, true));
    }

    [Theory, InlineData(true, true, "deleteSubnet"), InlineData(true, null, "deleteSubnet"), InlineData(false, null, "deleteSubnet")]
    [InlineData(true, true, "createSubnet")]
    public void Hardware_management(bool writes, bool? verified, string action)
    {
        // HardwareServices.cs:622-663, create verifies name/type and delete checks absence. The preview maps as read-only.
        const string tool = "ManageHardwareObject";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = action, ["dryRun"] = !writes, ["mayHaveChanged"] = writes };
        Check(tool, evidence, action == "createSubnet" ? "verified" : "verifiedAbsent", writes, verified, true,
            r => Host.HardwareContract.Map(tool, r, writes, true));
    }

    [Theory, MemberData(nameof(Verification)), InlineData(true, false)]
    public void Hardware_network_domain(bool writes, bool? verified)
    {
        // HardwareNetwork.cs:13-40, delete with a fresh composition. A preview uses the same action with readOnly=true.
        const string tool = "ManageNetworkDomain";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = "delete", ["dryRun"] = !writes,
            ["mayHaveChanged"] = writes, ["name"] = "Domain" };
        if (writes) evidence["writeReturned"] = true;
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.HardwareToolContract.MapResult(tool, r, !writes, true));
    }

    [Theory]
    [InlineData("delete", "countAfter", true), InlineData("deleteMappingRule", "ruleCountAfter", true)]
    [InlineData("delete", "countAfter", false), InlineData("deleteMappingRule", "ruleCountAfter", false)]
    public void Transfer_area_deletes_require_an_observed_count_for_readback(string action, string countKey, bool disposed)
    {
        var step = adaptertests::TiaMcp.Adapters.Contracts.Tests.WriteReadbackTests.DeleteTransferAreaWithCount(action, disposed);
        var reply = new Host.ResponseMessage { Message = step.Message, Meta = JsonSerializer.SerializeToNode(step.Meta)!.AsObject() };
        using var scope = Host.HardwareContract.UseRelease("21");
        var mapped = Host.HardwareToolContract.MapResult("ManageTransferArea", reply, false, true);
        var body = WriteStages.Stamp(mapped.StructuredContent!.AsObject());
        var meta = body["meta"]!;
        var data = body["data"]!.AsObject();
        Assert.Equal("succeeded", (string?)meta["outcome"]);
        Assert.Equal("done", (string?)meta["stages"]?["write"]);
        Assert.Equal(disposed ? "not-done" : "done", (string?)meta["stages"]?["readback"]);
        Assert.Equal(!disposed, data.ContainsKey("verifiedAbsent"));
        if (!disposed) Assert.True((bool?)data["verifiedAbsent"]);
        Assert.True(data.ContainsKey(countKey));
        Assert.Equal(disposed ? (int?)null : 0, (int?)data[countKey]);
        Assert.Equal(disposed, meta["warnings"]!.AsArray().Any(w => (string?)w?["details"]?["reason"] == "readback-failed"));
        if (disposed)
        {
            Assert.True((bool?)data["writeReturned"]);
            Assert.True((bool?)data["readbackFailed"]);
            Assert.Equal(countKey, (string?)data["phase"]);
            // The host redacts count errors in the public result. The adapter keeps the original diagnostic.
            var countError = Assert.IsType<string>(step.Meta[countKey + "Error"]);
            Assert.NotEmpty(countError);
            Assert.Equal(countError, step.Meta["nativeMessage"]);
            Assert.Equal(TiaMcp.Adapters.Contracts.ReadbackStep.Message, step.Message);
        }
    }

    [Theory, MemberData(nameof(Verification))]
    public void Drive_dcc_block(bool writes, bool? verified)
    {
        // DccAdapter.cs:318-356, exact block lookup after Delete.
        const string tool = "ManageDccBlock";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["chart"] = "Chart", ["action"] = writes ? "delete" : "read",
            ["dryRun"] = false, ["mayHaveChanged"] = writes };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.DriveToolContract.Map(tool, r, writes, true));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Security_certificate(bool writes, bool? verified)
    {
        // CertificateAdapter.cs:65,164-175, certificate deletion and refreshed lookup.
        const string tool = "ManagePlcCertificate";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = writes ? "delete" : "read",
            ["dryRun"] = false, ["mayHaveChanged"] = writes };
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.SecurityToolContract.MapResult(tool, r, !writes, false));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Optional_test_suite_exchange(bool writes, bool? verified)
    {
        // TestSuiteAdapter.cs:184-190,245-260, delete verifies presence again. The read-only form previews that action.
        const string tool = "ExchangeTestSuiteCase";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["action"] = "delete", ["category"] = "application",
            ["dryRun"] = !writes, ["mayHaveChanged"] = writes };
        if (verified == true) evidence["expectedPresenceVerified"] = true;
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.OptionalPackageContract.Map(tool, r, writes));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Classic_motion_axis(bool writes, bool? verified)
    {
        // PlcMotion.cs:117,207-227, deleteMapping confirms the alias is absent.
        const string tool = "ManageMotionAxis";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["objectPath"] = "Axis", ["action"] = writes ? "deleteMapping" : "read",
            ["mayHaveChanged"] = writes, ["dryRun"] = false };
        Check(tool, evidence, "verifiedAbsent", writes, verified, false, r => Host.ClassicMotionToolContract.Map(tool, r, !writes, true));
    }

    [Theory, MemberData(nameof(Verification))]
    public void Engineering_opc_ua_interface(bool writes, bool? verified)
    {
        // PlcB5OpcUa.cs:138-149, fresh interface collection after Delete.
        const string tool = "ManageOpcUaInterface";
        var evidence = new JsonObject { ["operationSuccess"] = true, ["dryRun"] = false, ["mayHaveChanged"] = writes,
            ["interfaceType"] = "ServerInterface", ["interfaceName"] = "Interface" };
        Check(tool, evidence, "verifiedAbsent", writes, verified, true, r => Host.EngineeringToolContract.Map(tool, r, writes));
    }
}
