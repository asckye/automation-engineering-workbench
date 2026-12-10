using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Engineering;
using TiaMcp.Engine.Tests.Redaction;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.V4;
using TiaOpenness.Shared;
using Xunit;

namespace TiaMcp.Engine.Tests;

// Pins every journal, approval, diagnostic and rollback redaction predicate and output to goldens generated before
// the sensitive-name vocabulary moved to one source. Regenerate only with TIA_MCP_UPDATE_GOLDEN=1 on unchanged code.
public sealed class RedactionEquivalenceTests
{
    private const string Project = "tests/KeptCode/TiaMcp.KeptCode.Tests";
    private const string Plain = RedactionGolden.Plain;

    private static readonly string[] NameColumns =
    {
        "pairName", "journal", "credential", "response", "approvalCard", "guard", "responseRemoved", "responseArrayRemoved",
        "evidenceCredential", "journalPairHidden", "diagnosticPairHidden", "diagnosticPrefixKept", "nativeFailurePairHidden",
        "rollbackCleanupRedacted"
    };

    [Fact]
    public void Name_predicates_match_the_golden()
    {
        var rows = RedactionGolden.Names().Select(name => new KeyValuePair<string, bool[]>(name, new[]
        {
            CallJournalPayload.IsCredentialPairName(name),
            CallJournalPayload.Sensitive(name),
            CallJournalPayload.IsCredentialName(name),
            CallJournalPayload.IsResponseCredentialName(name),
            ApprovalCardMasks(name),
            GuardMasks(name),
            ResponseRemoved(name, JsonValue.Create(Plain)),
            ResponseRemoved(name, new JsonArray("a", "b")),
            HostBehavior.IsEvidenceCredential(new KeyValuePair<string, JsonNode?>(name, JsonValue.Create(Plain))),
            !CallJournalPayload.Sanitize(new JsonObject { ["note"] = name + "=hunter2" }.ToJsonString()).Contains("hunter2"),
            !(NativeFailureDiagnostics.Text(name + "=hunter2") ?? "").Contains("hunter2"),
            NativeFailureDiagnostics.Text(name + "Error: detail") == name + "Error: detail",
            !NativeFailureText.Compose(name + "=hunter2", null, Array.Empty<string>()).Contains("hunter2"),
            CleanupPreviousValue(name) != Plain
        }));
        RedactionGolden.Verify(Project, "name-predicates.json", RedactionGolden.FlagTable(NameColumns, rows));
    }

    [Fact]
    public void Payload_outputs_match_the_golden()
    {
        var outputs = new List<KeyValuePair<string, string>>();
        void Add(string id, string function, Func<string?> run)
            => outputs.Add(new KeyValuePair<string, string>(id + " | " + function, RedactionGolden.WithoutDigests(RedactionGolden.Capture(run))));
        foreach (var (id, payload) in RedactionGolden.Payloads())
        {
            Add(id, "CallJournalPayload.Redact", () => CallJournalPayload.Redact(payload));
            Add(id, "CallJournalPayload.Sanitize", () => CallJournalPayload.Sanitize(payload));
            Add(id, "CallJournalPayload.Sanitize(bounded)", () => CallJournalPayload.Sanitize(payload, boundedText: true));
            Add(id, "CallJournalPayload.Sanitize(bounded,display)", () => CallJournalPayload.Sanitize(payload, true, true));
            Add(id, "CallJournalPayload.SanitizeApprovalCard", () => CallJournalPayload.SanitizeApprovalCard(payload));
            Add(id, "CallJournalPayload.SanitizeApprovalCard(display)", () => CallJournalPayload.SanitizeApprovalCard(payload, forDisplay: true));
            Add(id, "CallJournalPayload.RedactArguments", () => CallJournalPayload.RedactArguments(Node(payload))?.ToJsonString());
            Add(id, "CallJournalPayload.RedactGuardArguments", () => CallJournalPayload.RedactGuardArguments(Node(payload))?.ToJsonString());
            Add(id, "CallJournalPayload.ProtectPlanArguments", () => CallJournalPayload.ProtectPlanArguments(Node(payload))?.ToJsonString());
            Add(id, "CallJournalPayload.ProtectApprovalArguments", () => CallJournalPayload.ProtectApprovalArguments(Arguments(payload)).ToJsonString());
            Add(id, "CallJournalPayload.ApprovalWarning", () => CallJournalPayload.ApprovalWarning(Arguments(payload), payload));
            Add(id, "CanonicalJson.ArgumentHash", () => CanonicalJson.ArgumentHash(JsonSerializer.SerializeToElement(Node(payload))));
            Add(id, "NativeFailureDiagnostics.Text", () => NativeFailureDiagnostics.Text(payload));
            Add(id, "NativeFailureDiagnostics.Evidence",
                () => NativeFailureDiagnostics.Evidence(JsonSerializer.SerializeToElement(Node(payload))).GetRawText());
            Add(id, "NativeFailureText.Compose", () => NativeFailureText.Compose(payload, null, Array.Empty<string>()));
            Add(id, "NativeFailureText.BoundedMessage", () => NativeFailureText.BoundedMessage(payload, line => line));
            Add(id, "HostBehavior.RemoveResponseCredentials", () =>
            {
                var node = Node(payload);
                HostBehavior.RemoveResponseCredentials(node);
                return node?.ToJsonString();
            });
            Add(id, "EngineeringWriteJournal.Cleanup", () => CleanupPreviousValue(payload));
        }
        // Production rollback targets name the owner and property ("<owner>.<Property>: restore previous value").
        foreach (string name in RedactionGolden.Names())
            Add("target:" + name, "EngineeringWriteJournal.Cleanup(production target)",
                () => CleanupPreviousValue("Owner." + name + ": restore previous value"));
        RedactionGolden.Verify(Project, "payload-outputs.json", RedactionGolden.Outputs(outputs));
    }

    // Non-JSON text is carried as one string argument.
    private static JsonNode? Node(string payload)
    {
        try { return JsonNode.Parse(payload); }
        catch (JsonException) { return JsonValue.Create(payload); }
    }

    private static JsonObject Arguments(string payload) => Node(payload) is JsonObject obj ? obj : new JsonObject { ["value"] = Node(payload) };

    // The approval card and guard predicates are lambdas; observe them on a field nested below the argument object.
    private static bool ApprovalCardMasks(string name)
        => !CallJournalPayload.SanitizeApprovalCard(new JsonObject { ["x"] = new JsonObject { [name] = Plain } }.ToJsonString()).Contains(Plain);

    private static bool GuardMasks(string name)
        => !CallJournalPayload.RedactGuardArguments(new JsonObject { ["x"] = new JsonObject { [name] = Plain } })!.ToJsonString().Contains(Plain);

    private static bool ResponseRemoved(string name, JsonNode value)
    {
        var node = new JsonObject { [name] = value };
        HostBehavior.RemoveResponseCredentials(node);
        return !node.ContainsKey(name);
    }

    // The rollback journal reports the retained previous value of a failed undo unless the target names a credential.
    private static string? CleanupPreviousValue(string target)
    {
        var meta = new Dictionary<string, object?>();
        Assert.Throws<IOException>(() => EngineeringWriteJournal.Run(meta, () =>
        {
            EngineeringWriteJournal.Record(target, () => throw new InvalidOperationException("undo failed"), previous: Plain);
            throw new IOException("write failed");
        }));
        var cleanup = Assert.IsType<List<object?>>(meta["cleanupRequired"]);
        return (string?)Assert.IsType<Dictionary<string, object?>>(Assert.Single(cleanup))["previousValue"];
    }
}
