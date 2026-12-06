using System;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaOpenness.Core.Environment;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class DiagnosticRedactorTests
{
    [Theory]
    [InlineData("releaseKey")]
    [InlineData("processKey")]
    [InlineData("hostSessionKey")]
    [InlineData("publicKeyToken")]
    [InlineData("assemblyPublicKeyToken")]
    [InlineData("build.release-key")]
    [InlineData("worker_processKey")]
    [InlineData("currentHostSessionKey")]
    public void Operational_identifiers_stay_readable_in_configs_and_logs(string field)
    {
        var redactor = new DiagnosticRedactor();
        var config = redactor.Redact("{\"" + field + "\":\"21\"}", "json");
        Assert.Equal("21", (string?)JsonNode.Parse(config.Text)![field]);
        string log = field + ": 21, V21 took 21 ms";
        Assert.Equal(log, redactor.Redact(log).Text);
    }

    [Theory]
    [InlineData("X-Api.Key", true)]
    [InlineData("store_accessKey", true)]
    [InlineData("private.key", true)]
    [InlineData("signing-key", true)]
    [InlineData("client.secret.id", true)]
    [InlineData("refresh_token_expiry", true)]
    [InlineData("pwd", true)]
    [InlineData("public-key-token", false)]
    [InlineData("assembly.public-key-token", false)]
    [InlineData("apiKeyVersion", true)]
    [InlineData("encryptionKey", true)]
    [InlineData("sshKey", true)]
    [InlineData("sessionKey", true)]
    [InlineData("releaseKeyVersion", true)]
    [InlineData("pwdHint", true)]
    public void Structured_fields_assignments_flags_and_query_parameters_share_name_rules(string field, bool secret)
    {
        var redactor = new DiagnosticRedactor();
        Assert.Equal(secret, DiagnosticRedactor.SecretField(field));
        foreach (string input in new[] { field + ": value", "--" + field + " value", "?port=8765&" + field + "=value" })
        {
            string output = redactor.Redact(input).Text;
            if (secret) { Assert.Contains(DiagnosticRedactor.Mask, output); Assert.DoesNotContain("value", output); }
            else Assert.Equal(input, output);
        }
    }

    // FIX-REDACT-1 gap 8: the bare "sk" is a secret key; names that merely contain "sk" stay readable.
    [Theory]
    [InlineData("sk", true)]
    [InlineData("S_K", true)]
    [InlineData("s-k", true)]
    [InlineData("task", false)]
    [InlineData("disk", false)]
    [InlineData("desk", false)]
    [InlineData("skip", false)]
    [InlineData("sku", false)]
    public void Short_secret_key_name_is_masked_only_as_a_whole_name(string field, bool secret)
    {
        Assert.Equal(secret, DiagnosticRedactor.SecretField(field));
        var config = new DiagnosticRedactor().Redact("{\"" + field + "\":\"diag-value-1\"}", "json");
        Assert.Equal(secret, !config.Text.Contains("diag-value-1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("db_pwd=hunter2", "hunter2")]
    [InlineData("newPwd: x", "x")]
    [InlineData("?userPwd=x", "x")]
    public void Names_containing_pwd_mask_their_values(string input, string secret)
    {
        var result = new DiagnosticRedactor().Redact(input);
        Assert.DoesNotContain(secret, result.Text);
        Assert.Contains(DiagnosticRedactor.Mask, result.Text);
    }

    [Fact]
    public void A_readable_field_does_not_hide_a_later_credential_from_the_text_matcher()
    {
        var result = new DiagnosticRedactor().Redact("releaseKey: 21 api-key: sensitive");
        Assert.Equal("releaseKey: 21 api-key: \"" + DiagnosticRedactor.Mask + "\"", result.Text);
    }

    [Fact]
    public void Quoted_text_names_are_classified_as_a_whole()
    {
        var result = new DiagnosticRedactor().Redact("\"release key\": 21, \"access key\": \"sensitive\"");
        Assert.Equal("\"release key\": 21, \"access key\": \"" + DiagnosticRedactor.Mask + "\"", result.Text);
    }

    [Theory]
    [InlineData("error: \"password=hunter2\": bad", "hunter2")]
    [InlineData("\"use key=abc\": 1", "abc")]
    [InlineData("'use key:abc': 1", "abc")]
    public void Inline_credentials_inside_quoted_names_are_masked(string text, string secret)
    {
        var result = new DiagnosticRedactor().Redact(text);
        Assert.DoesNotContain(secret, result.Text);
        Assert.Contains(DiagnosticRedactor.Mask, result.Text);
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("abcd", DiagnosticRedactor.Mask)]
    [InlineData("s3cr3tvalue", DiagnosticRedactor.Mask)]
    public void Short_secrets_are_masked_only_in_their_field(string secret, string expectedEcho)
    {
        var redactor = new DiagnosticRedactor();
        var config = redactor.Redact("{\"apiKey\":\"" + secret + "\"}", "json");
        Assert.Equal(DiagnosticRedactor.Mask, (string?)JsonNode.Parse(config.Text)!["apiKey"]);
        Assert.Equal("echo " + expectedEcho, redactor.Redact("echo " + secret).Text);
    }

    [Fact]
    public void Xml_with_a_doctype_is_hidden()
    {
        var result = new DiagnosticRedactor().Redact("<!DOCTYPE configuration><configuration />", "xml");
        Assert.Equal(DiagnosticRedactor.Mask, result.Text);
        Assert.Equal(1, result.Rules["unparseable-hidden"]);
    }

    [Theory]
    [InlineData("key", "releaseKey", "21", "21")]
    [InlineData("name", "releaseKey", "21", "21")]
    [InlineData("key", "releaseKey", "V21.0", "V21.0")]
    [InlineData("key", "apiKey", "s3cr3tvalue", DiagnosticRedactor.Mask)]
    [InlineData("name", "apiKey", "s3cr3tvalue", DiagnosticRedactor.Mask)]
    public void Named_settings_keep_the_label_and_remember_only_secret_values(string field, string label, string value, string expected)
    {
        foreach (string format in new[] { "json", "text", "xml" })
        {
            var redactor = new DiagnosticRedactor();
            if (format == "xml")
            {
                var setting = new XElement("add", new XAttribute("value", value), new XAttribute(field, label));
                var result = XElement.Parse(redactor.Redact(setting.ToString(), format).Text);
                Assert.Equal(label, (string?)result.Attribute(field));
                Assert.Equal(expected, (string?)result.Attribute("value"));
            }
            else
            {
                var setting = new JsonObject { ["value"] = value, [field] = label };
                var result = JsonNode.Parse(redactor.Redact(setting.ToJsonString(), format).Text)!;
                Assert.Equal(label, (string?)result[field]);
                Assert.Equal(expected, (string?)result["value"]);
            }
            Assert.Equal($"echo {label} {expected}", redactor.Redact($"echo {label} {value}").Text);
        }
    }

    [Fact]
    public void Secret_objects_remember_nested_values_without_remembering_setting_labels()
    {
        var redactor = new DiagnosticRedactor();
        var result = redactor.Redact("{\"credentials\":[{\"key\":\"apiKey\",\"value\":\"s3cr3tvalue\"}]}", "json");
        Assert.Equal(DiagnosticRedactor.Mask, (string?)JsonNode.Parse(result.Text)!["credentials"]);
        Assert.Equal("echo apiKey " + DiagnosticRedactor.Mask, redactor.Redact("echo apiKey s3cr3tvalue").Text);
    }

    [Fact]
    public void Json_setting_labels_scrub_profile_paths()
    {
        var redactor = new DiagnosticRedactor(@"C:\Users\Al", "Al");
        var result = redactor.Redact("""{"name":"C:\\Users\\Al\\cfg","value":"1"}""", "json");
        Assert.Equal(@"%USERPROFILE%\cfg", (string?)JsonNode.Parse(result.Text)!["name"]);
    }

    [Fact]
    public void Json_name_setting_with_a_path_scrubs_the_account()
    {
        var redactor = new DiagnosticRedactor(@"C:\Users\Al", "Al");
        var result = redactor.Redact("""{"name":"Al","path":"settings","value":"1"}""", "json");
        Assert.Equal("[USER]", (string?)JsonNode.Parse(result.Text)!["name"]);
    }

    [Fact]
    public void Json_setting_labels_scrub_embedded_password_assignments()
    {
        var result = new DiagnosticRedactor().Redact("""{"name":"password=hunter2","value":"x"}""", "json");
        Assert.DoesNotContain("hunter2", result.Text);
        Assert.Equal("password=\"" + DiagnosticRedactor.Mask + "\"", (string?)JsonNode.Parse(result.Text)!["name"]);
    }

    [Fact]
    public void Xml_setting_labels_scrub_bearer_tokens()
    {
        var result = new DiagnosticRedactor().Redact("""<add key="Bearer abc123def" value="v"/>""", "xml");
        Assert.DoesNotContain("abc123def", result.Text);
        Assert.Equal("Bearer " + DiagnosticRedactor.Mask, (string?)XElement.Parse(result.Text).Attribute("key"));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("UserName")]
    [InlineData("account")]
    public void Xml_with_setting_labels_masks_short_accounts_in_account_attributes(string field)
    {
        var redactor = new DiagnosticRedactor(@"C:\Users\bob", "bob");
        var xml = new XElement("add", new XAttribute("key", "releaseKey"), new XAttribute("value", "21"),
            new XAttribute(field, "bob"), new XAttribute("tag", "bob"));
        var result = XElement.Parse(redactor.Redact(xml.ToString(), "xml").Text);
        Assert.Equal("[USER]", (string?)result.Attribute(field));
        Assert.Equal("bob", (string?)result.Attribute("tag"));
        Assert.Equal("releaseKey", (string?)result.Attribute("key"));
    }

    [Fact]
    public void Xml_with_a_setting_label_scrubs_names_and_profile_paths_in_text()
    {
        var redactor = new DiagnosticRedactor(@"C:\Users\Operator", "Operator");
        const string xml = """<Operator><add key="releaseKey" value="21" Operator="first" operator="second">C:\Users\Operator\cfg</add></Operator>""";
        var result = redactor.Redact(xml, "xml");
        Assert.DoesNotContain("Operator", result.Text, StringComparison.OrdinalIgnoreCase);
        var setting = XElement.Parse(result.Text).Element("add")!;
        Assert.Equal("releaseKey", (string?)setting.Attribute("key"));
        Assert.Contains(setting.Attributes(), attribute => attribute.Value == "first");
        Assert.Contains(setting.Attributes(), attribute => attribute.Value == "second");
        Assert.Equal(@"%USERPROFILE%\cfg", setting.Value);
    }

    [Fact]
    public void A_remembered_credential_is_scrubbed_when_it_appears_as_a_setting_label()
    {
        var redactor = new DiagnosticRedactor();
        redactor.Redact("""{"apiKey":"sample-4937"}""", "json");
        var json = redactor.Redact("""{"key":"sample-4937","value":"1"}""", "json");
        var xml = redactor.Redact("""<add key="sample-4937" value="1"/>""", "xml");
        Assert.Equal(DiagnosticRedactor.Mask, (string?)JsonNode.Parse(json.Text)!["key"]);
        Assert.Equal(DiagnosticRedactor.Mask, (string?)XElement.Parse(xml.Text).Attribute("key"));
    }

    [Theory]
    [InlineData("key")]
    [InlineData("keys")]
    [InlineData("ProtectedKey")]
    [InlineData("encryptionKey")]
    [InlineData("sshKey")]
    [InlineData("api_key")]
    [InlineData("X-API-Key")]
    [InlineData("accessToken")]
    [InlineData("refresh_token")]
    [InlineData("password")]
    [InlineData("passwd")]
    [InlineData("pwd")]
    [InlineData("clientSecret")]
    [InlineData("credentials")]
    [InlineData("Authorization")]
    [InlineData("Proxy-Authorization")]
    [InlineData("Cookie")]
    public void Nested_secret_fields_are_masked_even_when_values_are_arrays_or_objects(string field)
    {
        var redactor = new DiagnosticRedactor();
        foreach (string value in new[] { "\"private-one\"", "[\"private-one\"]", "{\"value\":\"private-one\"}" })
        {
            var result = redactor.Redact("{\"nested\":[{\"" + field + "\":" + value + "}],\"port\":8765}", "json");
            Assert.DoesNotContain("private-one", result.Text);
            Assert.Equal(8765, JsonNode.Parse(result.Text)!["port"]!.GetValue<int>());
            Assert.True(result.Rules.ContainsKey("secret-field"));
        }
    }

    [Theory]
    [InlineData("Authorization: Bearer private-one")]
    [InlineData("Proxy-Authorization: Basic private-one")]
    [InlineData("Authorization: Bearer\tprivate-one")]
    [InlineData("Proxy-Authorization: Basic\tprivate-one")]
    [InlineData("Authorization: Bearer\n\tprivate-one")]
    [InlineData("--http-api-key private-one --port 8765")]
    [InlineData("password='private-one'")]
    [InlineData("API_TOKEN=private-one")]
    [InlineData("GET http://localhost/?access_token=private-one&port=8765")]
    [InlineData("http://user:private-one@localhost/")]
    [InlineData("{\"password\":\"private-one\",broken")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nprivate-one\n-----END PRIVATE KEY-----")]
    public void Free_form_log_secret_shapes_are_removed(string input)
    {
        var result = new DiagnosticRedactor().Redact(input);
        Assert.DoesNotContain("private-one", result.Text); Assert.Contains(DiagnosticRedactor.Mask, result.Text); Assert.NotEmpty(result.Rules);
    }

    [Fact]
    public void Windows_accounts_and_profile_roots_are_masked_in_text_and_json()
    {
        var redactor = new DiagnosticRedactor();
        var name = System.Environment.UserName;
        string path = @"D:\Users\Other Operator\logs";
        var plain = redactor.Redact(name + " " + path).Text;
        Assert.DoesNotContain(name, plain, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"%USERPROFILE%\logs", plain);
        string json = System.Text.Json.JsonSerializer.Serialize(new { path, name });
        var output = redactor.Redact(json, "json").Text;
        Assert.DoesNotContain("Other Operator", output);
        Assert.DoesNotContain(name, output, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"\\dept\Profiles$\Al\Desktop\report.txt", @"%USERPROFILE%\Desktop\report.txt")]
    [InlineData(@"\\dept\Users\Other Operator\Documents", @"%USERPROFILE%\Documents")]
    [InlineData(@"\\dept\C$\Users\Al\Desktop\notes", @"%USERPROFILE%\Desktop\notes")]
    [InlineData(@"\\dept\Al$\Downloads", @"%USERPROFILE%\Downloads")]
    [InlineData(@"//dept/Home/al/Documents", @"%USERPROFILE%/Documents")]
    [InlineData(@"ORG\Al signed in as Al@corp.example.com", "[USER] signed in as [USER]")]
    [InlineData(@"user=Al started a process for the Al team", "user=[USER] started a process for the Al team")]
    public void Network_profiles_and_principals_preserve_unrelated_short_words(string input, string expected)
    {
        var redactor = new DiagnosticRedactor(@"C:\Users\Al", "Al");
        Assert.Equal(expected, redactor.Redact(input).Text);
    }

    [Fact]
    public void Redirected_profile_and_account_fields_are_masked_while_short_object_names_stay_readable()
    {
        var redactor = new DiagnosticRedactor(@"\\files\staff$\R&D\May", "May");
        string json = System.Text.Json.JsonSerializer.Serialize(new { path = @"\\files\staff$\R&D\May\docs", account = "May",
            tag = new { name = "May", description = "May run" } });
        var result = JsonNode.Parse(redactor.Redact(json, "json").Text)!;
        Assert.Equal(@"%USERPROFILE%\docs", (string?)result["path"]);
        Assert.Equal("[USER]", (string?)result["account"]);
        Assert.Equal("May", (string?)result["tag"]!["name"]);
        Assert.Equal("May run", (string?)result["tag"]!["description"]);
    }

    [Fact]
    public void Known_config_values_are_removed_from_unlabelled_logs_and_invalid_configs_are_hidden()
    {
        var redactor = new DiagnosticRedactor();
        redactor.Redact("{\"ProtectedKey\":\"private-one\"}", "json");
        Assert.DoesNotContain("private-one", redactor.Redact("debug echo private-one").Text);
        Assert.Equal(DiagnosticRedactor.Mask, redactor.Redact("{broken private-one", "json").Text);
        Assert.Equal(DiagnosticRedactor.Mask, redactor.Redact("<broken private-one", "xml").Text);
    }

    [Fact]
    public void Xml_settings_and_auth_strings_in_json_arrays_are_redacted()
    {
        var redactor = new DiagnosticRedactor();
        var xml = redactor.Redact("<configuration><add key=\"apiKey\" value=\"private-one\"/><password>private-two</password></configuration>", "xml");
        Assert.DoesNotContain("private-one", xml.Text); Assert.DoesNotContain("private-two", xml.Text);
        Assert.DoesNotContain("private-three", redactor.Redact("[\"Bearer private-three\"]", "json").Text);
    }
}
