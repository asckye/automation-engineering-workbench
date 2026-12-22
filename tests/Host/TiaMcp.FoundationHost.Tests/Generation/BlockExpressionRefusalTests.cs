using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.McpSdk;
using Xunit;

namespace TiaMcp.FoundationHost.Tests;

// Issue 47: a builder refusal names the operation and its field, says what is accepted, and never repeats the caller's text.
public sealed class BlockExpressionRefusalTests
{
    private const string Interface = """
        "blockNumber":5,"inputs":[{"name":"Button","datatype":"Bool"}],"outputs":[{"name":"Lamp","datatype":"Bool"}]
        """;
    private const string Statics = """
        ,"statics":[{"name":"PrevButton","datatype":"Bool"},{"name":"LampState","datatype":"Bool"}]
        """;
    private static JsonObject Block(bool fb, string operations) => JsonNode.Parse("{\"blockName\":\"FB5\"," + Interface + (fb ? Statics : "")
        + ",\"structuredText\":{\"operations\":" + operations + "}}")!.AsObject();

    private static async Task<JsonNode> Call(string tool, JsonObject arguments, bool forwarded)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var result = forwarded ? await fixture.Call("CallTool", new JsonObject { ["name"] = tool, ["arguments"] = arguments })
            : await fixture.Call(tool, arguments);
        return result.Structured()!;
    }

    private static void Refused(JsonNode body, string parameter, string reason, string? expected)
    {
        var error = body["error"]!;
        Assert.Equal("INVALID_ARGUMENT", (string?)error["code"]);
        Assert.True(parameter == (string?)error["details"]!["parameter"], error.ToJsonString());
        Assert.Contains(reason, (string?)error["message"]);
        Assert.Equal(expected, (string?)error["details"]!["expected"]);
        Assert.Equal("rejected-before-operation", (string?)body["meta"]!["outcome"]);
        Assert.DoesNotContain("PrevButton", error.ToJsonString());
    }

    public static IEnumerable<object[]> Expressions()
    {
        foreach (var (operation, field, reason) in new[]
        {
            ("""{"op":"if","condition":"#Button AND NOT #PrevButton"}""", "/condition", "op line"),
            ("""{"op":"elsif","condition":"\"Start\" AND \"PrevButton\""}""", "/condition", "quoted"),
            ("""{"op":"if","condition":"\"Start\" AND #PrevButton"}""", "/condition", "quoted"),
            ("""{"op":"assign","target":"#LampState","source":"NOT \"DB\".PrevButton"}""", "/source", "quoted"),
            ("""{"op":"assign","target":"#\"PrevButton 1\"","literalValue":"1"}""", "/target", "quoted"),
            ("""{"op":"line","items":[{"sym":"\"DB\".PrevButton[2].y"}]}""", "/items/0", "quoted"),
            ("""{"op":"assign","target":"#LampState","source":"NOT #PrevButton"}""", "/source", "op line"),
            ("""{"op":"assign","target":"#LampState + #PrevButton","literalValue":"1"}""", "/target", "op line"),
            ("""{"op":"symbol","name":"#PrevButton[1]"}""", "/name", "op line"),
            ("""{"op":"local","name":"PrevButton-1"}""", "/name", "op line"),
            ("""{"op":"line","items":[{"token":"IF"},{"sym":"NOT #PrevButton"}]}""", "/items/1", "op line"),
            ("""{"op":"if","condition":"TRUE"}""", "/condition", "literalValue"),
            ("""{"op":"assign","target":"#LampState","source":"false"}""", "/source", "literalValue"),
            ("""{"op":"assign","target":"#LampState","literalValue":"NOT #PrevButton"}""", "/literalValue", "constant"),
            ("""{"op":"line","items":[{"sym":"#LampState"},{"token":":="},{"lit":"NOT#PrevButton"}]}""", "/items/2", "constant")
        }) yield return new object[] { operation, field, reason };
    }

    [Theory, MemberData(nameof(Expressions))]
    public async Task An_expression_is_refused_at_its_field(string operation, string field, string reason)
    {
        foreach (bool fb in new[] { true, false })
        foreach (bool forwarded in new[] { false, true })
        {
            string parameter = fb ? "fbBlock" : "fcBlock";
            var body = await Call(fb ? "BuildPlcFbBlock" : "BuildPlcFcBlock", new JsonObject { ["outputReleaseKey"] = "21",
                [parameter] = Block(fb, "[{\"op\":\"newline\"}," + operation + "]") }, forwarded);
            Refused(body, "/" + parameter + "/structuredText/operations/1" + field, reason == "quoted" ? "One global name" : reason,
                reason == "constant" ? "one constant" : reason == "quoted" ? "one quoted global name" : "one variable name");
        }
        var fragment = await Call("BuildStructuredText", new JsonObject { ["outputReleaseKey"] = "21",
            ["structuredText"] = JsonNode.Parse("{\"operations\":[" + operation + "]}") }, false);
        Assert.Equal("/structuredText/operations/0" + field, (string?)fragment["error"]!["details"]!["parameter"]);
    }

    [Theory]
    [InlineData("""{"op":"if","condition":"#Button AND NOT #PrevButton"}""", "/condition")]
    [InlineData("""{"op":"assign","target":"#LampState","literalValue":"NOT #PrevButton"}""", "/literalValue")]
    [InlineData("""{"op":"if","condition":"\"Start\" AND #PrevButton"}""", "/condition")]
    [InlineData("""{"op":"assign","target":"#LampState","source":"NOT \"DB\".PrevButton"}""", "/source")]
    [InlineData("""{"op":"assign","target":"#\"PrevButton 1\"","literalValue":"1"}""", "/target")]
    [InlineData("""{"op":"line","items":[{"sym":"\"DB\".PrevButton[2].y"}]}""", "/items/0")]
    [InlineData("""{"op":"global","name":"DB..PrevButton"}""", "/name")]
    public async Task Build_and_import_names_the_same_field(string operation, string field)
    {
        foreach (bool fb in new[] { true, false })
        {
            var body = await Call("BuildAndImportPlcArtifact", new JsonObject { ["softwarePath"] = "", ["kind"] = fb ? "fb" : "fc",
                ["dryRun"] = true, ["spec"] = Block(fb, "[" + operation + "]") }, false);
            Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]!["code"]);
            Assert.True("/spec/structuredText/operations/0" + field == (string?)body["error"]!["details"]!["parameter"], body["error"]!.ToJsonString());
            Assert.DoesNotContain("PrevButton", body.ToJsonString());
        }
    }

    // No tool with this input is admitted to a batch, so a batch row cannot lose the location.
    [Theory]
    [InlineData("BuildPlcFbBlock", "fbBlock")]
    [InlineData("BuildPlcFcBlock", "fcBlock")]
    [InlineData("BuildStructuredText", "structuredText")]
    [InlineData("BuildAndImportPlcArtifact", "spec")]
    public async Task Batches_refuse_the_tool_itself(string tool, string parameter)
    {
        const string operations = """[{"op":"if","condition":"#Button AND NOT #PrevButton"}]""";
        var value = tool == "BuildStructuredText" ? JsonNode.Parse("{\"operations\":" + operations + "}")! : Block(parameter != "fcBlock", operations);
        var arguments = new JsonObject { [parameter] = value };
        if (parameter == "spec") { arguments["softwarePath"] = ""; arguments["kind"] = "fb"; }
        else arguments["outputReleaseKey"] = "21";
        foreach (string batch in new[] { "RunReadOnlyToolBatch", "PreviewToolBatch" })
        {
            var refused = await Call(batch, new JsonObject { ["expectedProject"] = "Fixture", ["operations"] = new JsonArray(
                new JsonObject { ["name"] = tool, ["arguments"] = arguments.DeepClone() }) }, false);
            Assert.Equal("/operations/0/name", (string?)refused["error"]!["details"]!["parameter"]);
        }
    }

    [Theory]
    [InlineData("BuildPlcUdt", "udt", """{"name":"U","members":[{"name":"A","datatype":"Bool"},{"name":"a","datatype":"Int"}]}""", "/members/1/name")]
    [InlineData("BuildPlcGlobalDb", "globalDb",
        """{"dbName":"D","dbNumber":1,"staticMembers":[{"name":"A","datatype":"Bool"},{"name":"A","datatype":"Int"}]}""", "/staticMembers/1/name")]
    [InlineData("BuildPlcGlobalDb", "globalDb", """{"dbName":"D","dbNumber":0,"staticMembers":[{"name":"A","datatype":"Bool"}]}""", "/dbNumber")]
    [InlineData("BuildPlcTagTable", "tagTable",
        """{"tableName":"T","tags":[{"name":"A","dataTypeName":"Bool","logicalAddress":"%I0.0"},{"name":"a","dataTypeName":"Bool","logicalAddress":"%I0.1"}]}""",
        "/tags/1/name")]
    [InlineData("BuildPlcTagTable", "tagTable",
        """{"tableName":"T","tags":[{"name":"A","dataTypeName":"Bool","logicalAddress":"I0.0"}]}""", "/tags/0/logicalAddress")]
    [InlineData("BuildPlcFcBlock", "fcBlock",
        """{"blockName":"B","blockNumber":0,"inputs":[],"outputs":[],"structuredText":{"operations":[{"op":"newline"}]}}""", "/blockNumber")]
    [InlineData("BuildPlcFbBlock", "fbBlock",
        """{"blockName":"B","blockNumber":-1,"structuredText":{"operations":[{"op":"newline"}]}}""", "/blockNumber")]
    [InlineData("BuildPlcLadFcBlock", "ladFcBlock",
        """{"blockName":"B","blockNumber":0,"networks":[{"call":{"callName":"C","parameters":[]}}]}""", "/blockNumber")]
    public async Task Rules_of_the_other_builders_name_their_field(string tool, string parameter, string value, string pointer)
    {
        var body = await Call(tool, new JsonObject { ["outputReleaseKey"] = "21", [parameter] = JsonNode.Parse(value) }, false);
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]!["code"]);
        Assert.True("/" + parameter + pointer == (string?)body["error"]!["details"]!["parameter"], body["error"]!.ToJsonString());
        Assert.False(string.IsNullOrEmpty((string?)body["error"]!["details"]!["expected"]));
    }

    [Fact]
    public async Task A_refusal_only_the_builder_knows_still_names_the_parameter()
    {
        // The input stays inside its limits; only the generated XML is too large.
        var items = new JsonArray(Enumerable.Range(0, 900).Select(_ => (JsonNode)new JsonObject { ["sym"] = "#Button" }).ToArray());
        var operations = new JsonArray(Enumerable.Range(0, 8)
            .Select(_ => (JsonNode)new JsonObject { ["op"] = "line", ["items"] = items.DeepClone() }).ToArray());
        var body = await Call("BuildPlcFbBlock", new JsonObject { ["outputReleaseKey"] = "21", ["fbBlock"] = Block(true, operations.ToJsonString()) }, false);
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error"]!["code"]);
        Assert.Equal("/fbBlock", (string?)body["error"]!["details"]!["parameter"]);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_line_form_writes_the_expression(bool forwarded)
    {
        var body = await Call("BuildPlcFbBlock", new JsonObject { ["outputReleaseKey"] = "21", ["fbBlock"] = Block(true, """
            [{"op":"line","items":[{"token":"IF"},{"sym":"#Button"},{"token":"AND"},{"token":"NOT"},{"sym":"#PrevButton"},{"token":"THEN"}]},
             {"op":"line","indent":4,"items":[{"sym":"#LampState"},{"token":":="},{"token":"NOT"},{"sym":"#LampState"}]},
             {"op":"endif"},
             {"op":"assign","target":"#PrevButton","source":"#Button"},
             {"op":"assign","target":"#Lamp","source":"#LampState"}]
            """) }, forwarded);
        Assert.True((bool?)body["ok"], body.ToJsonString());
        var data = forwarded && body["data"]?["xml"] == null ? body["data"]!["data"]! : body["data"]!;
        Assert.Equal("IF #Button AND NOT #PrevButton THEN\n    #LampState := NOT #LampState;\nEND_IF;\n#PrevButton := #Button;\n#Lamp := #LampState;\n",
            Text((string)data["xml"]!));
    }

    private static string Text(string xml)
    {
        var body = XDocument.Parse(xml).Descendants().Single(e => e.Name.LocalName == "StructuredText");
        return string.Concat(body.Elements().Select(e => e.Name.LocalName switch
        {
            "Token" => (string)e.Attribute("Text")!,
            "Blank" => new string(' ', (int?)e.Attribute("Num") ?? 1),
            "NewLine" => "\n",
            _ => (string?)e.Attribute("Scope") == "LocalVariable"
                ? "#" + string.Join(".", e.Descendants().Where(c => c.Name.LocalName == "Component").Select(c => (string)c.Attribute("Name")!)) : e.Value
        }));
    }

    [Theory]
    [InlineData("BuildPlcFbBlock", "fbBlock")]
    [InlineData("BuildPlcFcBlock", "fcBlock")]
    [InlineData("BuildStructuredText", "structuredText")]
    [InlineData("BuildAndImportPlcArtifact", "spec")]
    public void The_published_schema_states_the_rule(string tool, string parameter)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string schema = fixture.Schema(tool).GetProperty("properties").GetProperty(parameter).GetRawText();
        var texts = JsonNode.Parse(schema)!;
        foreach (string field in new[] { "condition", "source", "items", "sym", "token", "lit", "raw" })
            Assert.False(string.IsNullOrEmpty(Description(texts, field)), tool + " " + field);
        Assert.Contains("no expression", Description(texts, "condition"));
        Assert.Contains("no expression", Description(texts, "source"));
    }

    private static string? Description(JsonNode? node, string field) => node switch
    {
        JsonObject value => (string?)(value["properties"]?[field]?["description"])
            ?? value.Select(child => Description(child.Value, field)).FirstOrDefault(text => text != null),
        JsonArray items => items.Select(child => Description(child, field)).FirstOrDefault(text => text != null),
        _ => null
    };
}
