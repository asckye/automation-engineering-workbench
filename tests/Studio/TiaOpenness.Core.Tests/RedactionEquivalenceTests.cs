using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Redaction;
using TiaOpenness.Core.Environment;
using TiaOpenness.Shared;
using Xunit;

namespace TiaOpenness.Core.Tests;

// Pins the diagnostic bundle redactor and Studio Core's journal copy to goldens generated before the sensitive-name
// vocabulary moved to one source. Regenerate only with TIA_MCP_UPDATE_GOLDEN=1 on unchanged code.
public sealed class RedactionEquivalenceTests
{
    private const string Project = "tests/Studio/TiaOpenness.Core.Tests";
    private const string Profile = @"C:\Users\opx";
    private const string Account = "opx";

    private static readonly string[] NameColumns =
    {
        "diagnosticSecretField", "diagnosticJsonMasked", "diagnosticSettingMasked", "diagnosticAccountMasked",
        "journalPairName", "journal", "journalCredential", "journalResponse"
    };

    [Fact]
    public void Name_predicates_match_the_golden()
    {
        var rows = RedactionGolden.Names().Select(name => new KeyValuePair<string, bool[]>(name, new[]
        {
            DiagnosticRedactor.SecretField(name),
            !Redact(new JsonObject { [name] = RedactionGolden.Plain }.ToJsonString(), "json").Contains(RedactionGolden.Plain),
            !Redact(new JsonObject { ["key"] = name, ["value"] = RedactionGolden.Plain }.ToJsonString(), "json").Contains(RedactionGolden.Plain),
            !Redact(new JsonObject { [name] = Account, ["path"] = "x" }.ToJsonString(), "json").Contains(Account),
            CallJournalPayload.IsCredentialPairName(name),
            CallJournalPayload.Sensitive(name),
            CallJournalPayload.IsCredentialName(name),
            CallJournalPayload.IsResponseCredentialName(name)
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
            foreach (string format in new[] { "text", "json", "xml" })
                Add(id, "DiagnosticRedactor.Redact(" + format + ")", () => Redact(payload, format));
            Add(id, "CallJournalPayload.Redact", () => CallJournalPayload.Redact(payload));
            Add(id, "CallJournalPayload.Sanitize(bounded)", () => CallJournalPayload.Sanitize(payload, boundedText: true));
            Add(id, "CallJournalPayload.SanitizeApprovalCard", () => CallJournalPayload.SanitizeApprovalCard(payload));
        }
        RedactionGolden.Verify(Project, "payload-outputs.json", RedactionGolden.Outputs(outputs));
    }

    // A fresh redactor per call: remembered secrets must not leak between corpus entries.
    private static string Redact(string text, string format)
    {
        var result = new DiagnosticRedactor(Profile, Account).Redact(text, format);
        return result.Text + "\n-- rules: " + string.Join(", ", result.Rules.OrderBy(rule => rule.Key, StringComparer.Ordinal)
            .Select(rule => rule.Key + "=" + rule.Value));
    }
}
