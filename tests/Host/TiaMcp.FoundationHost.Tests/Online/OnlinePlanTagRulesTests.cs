using System.Text.Json.Nodes;
using TiaMcp.FoundationHost;
using Xunit;

[Collection(BundleSelectionCollection.Name)]
public sealed class OnlinePlanTagRulesTests
{
    [Theory]
    [InlineData("14sp1"), InlineData("21")]
    public async Task Symbolic_paths_and_provider_options_have_separate_rules(string release)
    {
        using var worker = new WorkerClient(release, "missing", "missing", false) { Bundled = false };
        async Task<JsonNode> Plan(string name, JsonObject args)
        {
            var inner = FamilyToolContract.Create(worker, release).OfType<FoundationTool>().Single(t => t.ProtocolTool.Name == name);
            return await ToolHintOnceTests.Invoke(new FoundationV4Tool(inner, release), args);
        }
        foreach (var tag in new[] { "MotorRun", "DB_HMI.Start", "\"DB_HMI\".Start", "\"DB_HMI\".\"StartDelay\"", "DB_HMI.UpdateRate" })
        {
            var result = await Plan("PlanOnlineReadOnlyMonitoring", new() { ["softwarePath"] = "PLC_1", ["tagPaths"] = new JsonArray(tag) });
            Assert.True((bool?)result["ok"], result.ToJsonString());
        }
        foreach (var tag in new[] { "%M0.0", "" })
        {
            var result = await Plan("PlanOnlineReadOnlyMonitoring", new() { ["softwarePath"] = "PLC_1", ["tagPaths"] = new JsonArray(tag) });
            Refused(result, tag.Length == 0 ? "tagPaths/0" : "tagPaths");
        }
        Refused(await Plan("PlanOnlineReadOnlyMonitoring", new() {
            ["softwarePath"] = "PLC_1", ["tagPaths"] = new JsonArray("DB_HMI.Start"), ["mode"] = "x" }), "mode");
        var provider = new JsonObject { ["provider"] = "opcua", ["endpoint"] = "opc.tcp://fixture:4840",
            ["tagPaths"] = new JsonArray("DB_HMI.Start"), ["options"] = new JsonObject { ["source"] = "force-table" } };
        Refused(await Plan("PlanOnlineReadOnlyDataProvider", provider), "options");
        provider["options"] = new JsonObject { ["pollMs"] = 1000, ["source"] = "watch-table-export" };
        var accepted = await Plan("PlanOnlineReadOnlyDataProvider", provider);
        Assert.True((bool?)accepted["ok"], accepted.ToJsonString());
        provider["provider"] = "x";
        Refused(await Plan("PlanOnlineReadOnlyDataProvider", provider), "provider");
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Global_tag_names_are_accepted_by_both_planners(string release)
    {
        string[] names = ["MotorRun", "\"Motor Run\"", "Start_1", "PT100", "PC1", "PL1", "PM1", "PFB1", "\"EW10\"", "\"PAW256\""];
        using var fixture = new DiscoveryFixture(release);
        foreach (var result in await PlanTags(fixture, names))
        {
            Assert.True((bool?)result["ok"], result.ToJsonString());
            Assert.Equal(names, result["data"]!["acceptedTags"]!.AsArray().Select(tag => (string)tag!));
        }
    }

    [Theory, InlineData("14sp1"), InlineData("21")]
    public async Task Bare_operand_names_stay_refused_as_addresses(string release)
    {
        using var fixture = new DiscoveryFixture(release);
        foreach (string address in new[] { "T1", "C5", "FB10", "DB1", "MW10", "I0.0", "EW10", "EB0", "ED4", "AW10", "AB1", "AD0",
            "E0.0", "A0.0", "PEW256", "PAW256", "PIW256", "PQW256", "%ew10" })
            foreach (var result in await PlanTags(fixture, [address]))
            {
                Refused(result, "tagPaths");
                string message = (string)result["error"]!["message"]!;
                Assert.Contains("Absolute address", message);
                Assert.Contains("quoted symbol name", message);
            }
        foreach (var result in await PlanTags(fixture, ["\"T1\""]))
        {
            Assert.True((bool?)result["ok"], result.ToJsonString());
            Assert.Equal("\"T1\"", (string?)Assert.Single(result["data"]!["acceptedTags"]!.AsArray()));
        }
    }

    private static async Task<JsonNode[]> PlanTags(DiscoveryFixture fixture, string[] tagPaths) =>
        [await fixture.Call("PlanOnlineReadOnlyMonitoring", new { softwarePath = "PLC", tagPaths }),
         await fixture.Call("PlanOnlineReadOnlyDataProvider", new { provider = "opcua", endpoint = "opc.tcp://fixture:4840", tagPaths })];

    private static void Refused(JsonNode result, string parameter)
    {
        Assert.False((bool?)result["ok"], result.ToJsonString());
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Equal("/" + parameter, (string?)result["error"]?["details"]?["parameter"]);
        Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
    }
}
