using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Redaction;
using TiaOpenness.Gui.Services;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// Pins the approval page parameter masking to goldens generated before the sensitive-name vocabulary moved to one
// source. Regenerate only with TIA_MCP_UPDATE_GOLDEN=1 on unchanged code.
public sealed class RedactionEquivalenceTests
{
    private const string Project = "tests/Workbench/TiaOpenness.Gui.Tests";
    private static readonly string[] NameColumns = { "approvalParameterMasked", "approvalNestedParameterMasked" };

    [Fact]
    public void Name_predicates_match_the_golden()
    {
        var rows = RedactionGolden.Names().Select(name => new KeyValuePair<string, bool[]>(name, new[]
        {
            Masked(new JsonObject { [name] = RedactionGolden.Plain }),
            Masked(new JsonArray(new JsonObject { ["x"] = new JsonObject { [name] = RedactionGolden.Plain } }))
        }));
        RedactionGolden.Verify(Project, "name-predicates.json", RedactionGolden.FlagTable(NameColumns, rows));
    }

    [Fact]
    public void Payload_outputs_match_the_golden()
    {
        var outputs = new List<KeyValuePair<string, string>>();
        foreach (var (id, payload) in RedactionGolden.Payloads())
        {
            outputs.Add(new KeyValuePair<string, string>(id + " | FeatureJson.ApprovalParameters",
                RedactionGolden.Capture(() => FeatureJson.ApprovalParameters(payload)?.ToJsonString())));
            outputs.Add(new KeyValuePair<string, string>(id + " | FeatureJson.Redact", RedactionGolden.Capture(() => FeatureJson.Redact(payload))));
        }
        RedactionGolden.Verify(Project, "payload-outputs.json", RedactionGolden.Outputs(outputs));
    }

    private static bool Masked(JsonNode parameters)
        => !FeatureJson.ApprovalParameters(parameters.ToJsonString())!.ToJsonString().Contains(RedactionGolden.Plain);
}
