using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using TiaOpenness.Shared;
using Xunit;

namespace TiaMcp.Engine.Tests;

public sealed class CredentialNameTests
{
    [Theory]
    [InlineData("PASs-word", true)]
    [InlineData("passwd", true)]
    [InlineData("pass.phrase", true)]
    [InlineData("clientSecret", true)]
    [InlineData("credentialSet", true)]
    [InlineData("proxyAuthorization", true)]
    [InlineData("pwd", true)]
    [InlineData("S_K", true)]
    [InlineData("serviceAPIKey", true)]
    [InlineData("accessKey", true)]
    [InlineData("private-key", true)]
    [InlineData("secretKey", true)]
    [InlineData("signing_key", true)]
    [InlineData("keyword", false)]
    [InlineData("accessKeyId", false)]
    [InlineData("entryKey", false)]
    [InlineData("previewToken", false)]
    [InlineData("sketch", false)]
    public void Credential_names_follow_normalized_markers_and_key_suffixes(string name, bool expected)
        => Assert.Equal(expected, CallJournalPayload.IsCredentialName(name));

    [Fact]
    public void Guard_pair_extensions_preserve_the_existing_approval_digest_and_card()
    {
        const string note = """passphrase=alpha authorization=beta password="gamma" <Password>delta</Password> password=epsilon""";
        var raw = new JsonObject { ["note"] = note };
        // FIX-REDACT-1 (approved 2026-12-06): passphrase is an assignment marker, so its value is masked like the password.
        var reviewed = new JsonObject { ["note"] = note.Replace("alpha", CallJournalPayload.Hidden).Replace("epsilon", CallJournalPayload.Hidden) };
        var card = PendingApproval.Create("engine", "21", "WriteFixture", raw.ToJsonString(), "{}", 120);
        var credential = PendingApproval.DigestArguments(new JsonObject { ["password"] = "epsilon", ["passphrase"] = "alpha" });
        var digestArguments = new JsonObject { ["note"] = note.Replace("alpha", credential["passphrase"]!.GetValue<string>())
            .Replace("epsilon", credential["password"]!.GetValue<string>()) };
        var expected = new JsonObject { ["releaseKey"] = "21", ["tool"] = "WriteFixture",
            ["identity"] = new JsonObject(), ["arguments"] = digestArguments };
        Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(expected)), card.ArgumentDigest);
        Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(digestArguments)), card.InvocationArgumentsDigest);
        Assert.True(JsonNode.DeepEquals(reviewed, JsonNode.Parse(card.ParametersJson)));
    }

    [Theory]
    [InlineData("password=ab,cd", "password=••••,cd")]
    [InlineData("Authorization: Digest x", "Authorization: Digest x")]
    [InlineData("note {\"password\":\"ab,cd\"}", "note {\"password\":\"ab,cd\"}")]
    public void Audit_note_masking_preserves_approval_digest_and_display(string note, string approved)
    {
        var arguments = new JsonObject { ["note"] = note };
        var card = PendingApproval.Create("engine", "21", "WriteFixture", arguments.ToJsonString(), "{}", 120);
        var expected = new JsonObject { ["note"] = approved };
        var credential = PendingApproval.DigestArguments(new JsonObject { ["password"] = "ab" });
        var digestArguments = new JsonObject { ["note"] = approved.Replace(CallJournalPayload.Hidden, credential["password"]!.GetValue<string>()) };
        var review = new JsonObject { ["releaseKey"] = "21", ["tool"] = "WriteFixture", ["identity"] = new JsonObject(), ["arguments"] = digestArguments };
        Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(review)), card.ArgumentDigest);
        Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(digestArguments)), card.InvocationArgumentsDigest);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(card.ParametersJson)));
    }

    [Theory]
    [InlineData("14sp1")]
    [InlineData("15.1")]
    [InlineData("16")]
    [InlineData("17")]
    [InlineData("18")]
    [InlineData("19")]
    [InlineData("20")]
    [InlineData("21")]
    public void Baseline_lists_only_reviewed_credential_properties(string release)
    {
        string root = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        using var baseline = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "manifest", "contracts", "v4", "baseline", release + ".json")));
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var responseNames = new SortedSet<string>(StringComparer.Ordinal);
        void Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var item in node.EnumerateArray()) Visit(item);
            if (node.ValueKind != JsonValueKind.Object) return;
            foreach (var member in node.EnumerateObject())
            {
                if (CallJournalPayload.IsCredentialName(member.Name)) names.Add(member.Name);
                if (CallJournalPayload.IsResponseCredentialName(member.Name)) responseNames.Add(member.Name);
                Visit(member.Value);
            }
        }
        Visit(baseline.RootElement.GetProperty("schemas"));
        Assert.Empty(names);
        Assert.Empty(responseNames);
        Visit(baseline.RootElement);
        var expected = new List<string> { "password" };
        if (release != "14sp1")
            expected.AddRange(new[] { "blockBindingPassword", "masterSecretPassword", "moduleAccessPassword", "newPassword", "umacPassword" });
        if (release is not ("14sp1" or "15.1" or "16")) expected.Add("serverPassword");
        Assert.Equal(expected.OrderBy(name => name, StringComparer.Ordinal), names);
        Assert.Equal(expected.OrderBy(name => name, StringComparer.Ordinal), responseNames);
    }

    // FIX-REDACT-1 gap 2: "pwd" anywhere in the normalised name, for the journal, approval card and response rules.
    [Theory]
    [InlineData("plcPwd")]
    [InlineData("dbPwd")]
    [InlineData("pwd_old")]
    [InlineData("Plc.PwdHash")]
    public void Pwd_inside_a_name_is_a_credential_for_every_journal_rule(string name)
    {
        Assert.True(CallJournalPayload.IsCredentialName(name));
        Assert.True(CallJournalPayload.IsResponseCredentialName(name));
        Assert.True(CallJournalPayload.Sensitive(name));
        string card = CallJournalPayload.SanitizeApprovalCard(new JsonObject { ["x"] = new JsonObject { [name] = "pwd-value-1" } }.ToJsonString());
        Assert.DoesNotContain("pwd-value-1", card);
    }

    // FIX-REDACT-1 gap 1: the journal digest rule covers passphrases and cookies; the Open Pipe correlation id stays visible.
    [Theory]
    [InlineData("passphrase", true)]
    [InlineData("x_passphrase", true)]
    [InlineData("cookie", true)]
    [InlineData("setCookie", true)]
    [InlineData("Session-Cookie", true)]
    [InlineData("clientCookie", false)]
    [InlineData("ClientCookie", false)]
    [InlineData("sk", true)]
    [InlineData("task", false)]
    [InlineData("skip", false)]
    public void Journal_digest_rule_covers_passphrases_and_cookies(string name, bool expected)
    {
        Assert.Equal(expected, CallJournalPayload.Sensitive(name));
        var arguments = CallJournalPayload.RedactArguments(new JsonObject { [name] = "digest-value-1" })!.ToJsonString();
        Assert.Equal(expected, !arguments.Contains("digest-value-1", StringComparison.Ordinal));
    }

    // FIX-REDACT-1 gap 3: passphrase and cookie assignments in free text.
    [Theory]
    [InlineData("passphrase=pp2 next")]
    [InlineData("ssh.passphrase: pp2")]
    [InlineData("Cookie: pp2")]
    [InlineData("setCookie=pp2")]
    public void Journal_text_masks_passphrase_and_cookie_assignments(string note)
    {
        string journal = CallJournalPayload.Sanitize(new JsonObject { ["note"] = note }.ToJsonString());
        Assert.DoesNotContain("pp2", journal);
        Assert.Contains(CallJournalPayload.Hidden, journal);
        Assert.True(CallJournalPayload.IsCredentialPairName(note.Substring(0, note.IndexOfAny(new[] { '=', ':' }))));
    }
}
