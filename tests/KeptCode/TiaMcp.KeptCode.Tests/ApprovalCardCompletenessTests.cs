using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using TiaMcpServer.ModelContextProtocol;
using TiaOpenness.Shared;
using Xunit;

namespace TiaMcp.Engine.Tests
{
    // The approval card lists every item it approves, or marks exactly what it shortened with the sha256 of the complete value.
    public sealed class ApprovalCardCompletenessTests
    {
        [Theory]
        [InlineData("WritePlcWebVars", "writes")]
        [InlineData("WriteUnifiedRuntimeTags", "writes")]
        [InlineData("WritePlcSimAdvancedTags", "values")]
        public void Online_write_card_lists_every_item_up_to_the_limit_and_refuses_more(string tool, string parameter)
        {
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal(tool, Items(parameter, 128)));
            var card = JsonNode.Parse(PendingApproval.Create("fixture", "21", tool, Items(parameter, 128).ToJsonString(), null, 30).ParametersJson)!;
            Assert.Equal(128, Assert.IsType<JsonArray>(card[parameter]).Count);
            Assert.Equal((parameter, PendingApproval.OnlineWriteItemsMessage), PendingApproval.OnlineWriteDisplayRefusal(tool, Items(parameter, 129)));
        }

        [Fact]
        public void Online_write_refusal_names_the_reason()
        {
            var deep = Items("writes", 1);
            JsonNode value = 1;
            for (int i = 0; i < 16; i++) value = new JsonObject { ["v"] = value };
            deep["writes"]![0]!["value"] = value;
            Assert.Equal(("writes", PendingApproval.OnlineWriteDepthMessage), PendingApproval.OnlineWriteDisplayRefusal("WriteUnifiedRuntimeTags", deep));
            var key = Items("writes", 1);
            key["writes"]![0]!.AsObject()[new string('k', 129)] = 1;
            Assert.Equal(("writes", PendingApproval.OnlineWriteKeyMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", key));
            var large = Items("writes", 100);
            foreach (var write in large["writes"]!.AsArray()) write!["value"] = new string('x', 700);
            Assert.Equal(("writes", PendingApproval.OnlineWriteSizeMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", large));
            Assert.EndsWith("split the call or shorten values.", PendingApproval.OnlineWriteSizeMessage, StringComparison.Ordinal);
            var hashed = Items("writes", 1);
            hashed["writes"]![0]!["value"] = new string('x', 5000);
            Assert.Equal(("writes", PendingApproval.OnlineWriteLongValueMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", hashed));
        }

        [Fact]
        public void Online_write_whose_arguments_cannot_be_shown_is_refused()
        {
            // Arguments nested past the JSON reader depth cannot be sanitised, so the card would show no parameters at all.
            var args = Items("writes", 1);
            JsonNode value = 1;
            for (int i = 0; i < 70; i++) value = new JsonObject { ["v"] = value };
            args["writes"]![0]!["value"] = value;
            Assert.Equal(("writes", PendingApproval.OnlineWriteUnavailableMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WriteFixture", args));
        }

        [Fact]
        public void Online_write_refusal_decides_on_the_card_with_its_output_paths()
        {
            // The arguments alone fit the card; the full output path that Create adds pushes it over the limit.
            var args = FilledToLimit("ManagePlcDataBlockSnapshot", new JsonObject { ["action"] = "exportSnapshot", ["exportPath"] = "snapshot.json" });
            var card = JsonNode.Parse(PendingApproval.Create("fixture", "21", "ManagePlcDataBlockSnapshot", args.ToJsonString(), null, 30)
                .ParametersJson)!;
            Assert.True((bool)card["displayTruncated"]!);
            Assert.Equal(("rows", PendingApproval.OnlineWriteSizeMessage),
                PendingApproval.OnlineWriteDisplayRefusal("ManagePlcDataBlockSnapshot", args));
        }

        [Fact]
        public void Online_write_card_counts_masked_credential_fields_without_hashing_them()
        {
            var args = Items("writes", 2);
            args["password"] = "plain-fixture-secret";
            // Values the caller already wrote as the bullet are shown as they are and neither counted nor refused.
            args["writes"]![1]!["value"] = "••••";
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            var card = JsonNode.Parse(PendingApproval.Create("fixture", "21", "WritePlcWebVars", args.ToJsonString(), null, 30).ParametersJson)!;
            Assert.Equal(1, (int)card["$masked"]!);
            Assert.Equal("••••", (string?)card["writes"]![1]!["value"]);
            string json = card.ToJsonString();
            Assert.DoesNotContain("plain-fixture-secret", json, StringComparison.Ordinal);
            Assert.DoesNotContain(PendingApproval.Hash("plain-fixture-secret"), json, StringComparison.Ordinal);
            // Every online-write card carries the count, also when nothing is hidden: it marks the card as host-masked only.
            Assert.Equal(0, (int)JsonNode.Parse(PendingApproval.Create("fixture", "21", "WritePlcWebVars", Items("writes", 1).ToJsonString(), null, 30)
                .ParametersJson)!["$masked"]!);
            Assert.Null(JsonNode.Parse(PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30).ParametersJson)!["$masked"]);
        }

        [Fact]
        public void Online_write_value_containing_a_secret_parameter_is_refused_with_that_reason()
        {
            var args = Items("writes", 1);
            args["password"] = "1";
            args["writes"]![0]!["value"] = "line 1 ready";
            Assert.Equal(("writes", PendingApproval.OnlineWriteSecretTextMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            Assert.Contains("contains text equal to a secret parameter", PendingApproval.OnlineWriteSecretTextMessage, StringComparison.Ordinal);
        }

        [Fact]
        public void Online_write_name_the_host_shows_is_neither_masked_nor_refused()
        {
            var args = new JsonObject { ["confirmRun"] = true, ["dryRun"] = false, ["scenario"] = new JsonObject { ["instance"] = "OwnedFixture",
                ["steps"] = new JsonArray(new JsonObject { ["write"] = new JsonObject { ["resetToken"] = 1 } }) } };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("RunPlcSimAdvancedTestScenario", args));
            var card = JsonNode.Parse(PendingApproval.Create("fixture", "21", "RunPlcSimAdvancedTestScenario", args.ToJsonString(), null, 30)
                .ParametersJson)!;
            Assert.Equal(1, (int)card["scenario"]!["steps"]![0]!["write"]!["resetToken"]!);
            Assert.Equal(0, (int)card["$masked"]!);
        }

        [Theory]
        [InlineData("{STOP••••")]
        [InlineData("{STOP")]
        [InlineData("note token: fixture-token-value")]
        public void Online_write_value_the_card_would_mask_is_refused(string value)
        {
            var args = Items("writes", 1);
            args["password"] = "plain-fixture-secret";
            args["writes"]![0]!["value"] = value;
            Assert.Equal(("writes", PendingApproval.OnlineWriteUnavailableMessage), PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
        }

        [Fact]
        public void Long_name_shown_as_its_hash_keeps_a_caller_key_with_the_same_text()
        {
            string longName = new string('k', 129), hashed = PendingApproval.Hash(longName);
            var args = new JsonObject { ["rows"] = new JsonObject { [longName] = "long", [hashed] = "literal" } };
            var rows = JsonNode.Parse(PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30).ParametersJson)!["rows"]!;
            Assert.Equal(new[] { "long", "literal" }, rows.AsObject().Select(pair => (string?)pair.Value));
            Assert.Equal("long", (string?)rows[hashed]);
            Assert.Equal("literal", (string?)rows[hashed + " [2]"]);
        }

        [Fact]
        public void Simulator_scenario_steps_are_listed_up_to_the_limit()
        {
            JsonObject Scenario(int count) => new JsonObject { ["confirmRun"] = true, ["dryRun"] = false,
                ["scenario"] = new JsonObject { ["instance"] = "OwnedFixture", ["mode"] = "default",
                    ["steps"] = new JsonArray(Enumerable.Range(0, count).Select(i => (JsonNode)new JsonObject { ["waitMs"] = i }).ToArray()) } };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("RunPlcSimAdvancedTestScenario", Scenario(128)));
            var card = JsonNode.Parse(PendingApproval.Create("fixture", "21", "RunPlcSimAdvancedTestScenario", Scenario(128).ToJsonString(), null, 30)
                .ParametersJson)!;
            Assert.Equal(128, card["scenario"]!["steps"]!.AsArray().Count);
            Assert.Equal(("scenario", PendingApproval.OnlineWriteItemsMessage),
                PendingApproval.OnlineWriteDisplayRefusal("RunPlcSimAdvancedTestScenario", Scenario(129)));
        }

        [Fact]
        public void Caller_keys_cannot_pose_as_card_markers()
        {
            var args = Items("writes", 1);
            args["password"] = "plain-fixture-secret";
            args["$masked"] = 99;
            args["$truncated"] = new JsonObject { ["shown"] = 1, ["total"] = 999, ["sha256"] = new string('a', 64) };
            args["\\$truncated"] = "already escaped";
            var card = JsonNode.Parse(PendingApproval.Create("fixture", "21", "WritePlcWebVars", args.ToJsonString(), null, 30).ParametersJson)!;
            Assert.Equal(1, (int)card["$masked"]!);
            Assert.Equal(99, (int)card["\\$masked"]!);
            Assert.Null(card["$truncated"]);
            Assert.Equal(999, (int)card["\\$truncated"]!["total"]!);
            Assert.Equal("already escaped", (string?)card["\\\\$truncated"]);
        }

        [Fact]
        public void Open_pipe_write_request_is_refused_past_the_card_limit()
        {
            JsonObject Request(int count) => new JsonObject { ["request"] = new JsonObject { ["message"] = "WriteTag",
                ["params"] = new JsonObject { ["tags"] = new JsonArray(Enumerable.Range(0, count)
                    .Select(i => (JsonNode)new JsonObject { ["name"] = "Tag_" + i, ["value"] = i }).ToArray()) } } };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("InvokeUnifiedOpenPipe", Request(128)));
            Assert.Equal(("request", PendingApproval.OnlineWriteItemsMessage),
                PendingApproval.OnlineWriteDisplayRefusal("InvokeUnifiedOpenPipe", Request(129)));
        }

        [Fact]
        public void Credential_card_replaced_as_a_summary_carries_the_sanitised_argument_sha256()
        {
            var args = new JsonObject { ["softwarePath"] = "PLC_1", ["password"] = "workbench:compile",
                ["rows"] = new JsonArray(Enumerable.Range(0, 128).Select(i => (JsonNode)new string('x', 600)).ToArray()) };
            var pending = PendingApproval.Create("fixture", "21", "CompilePlcSoftware", args.ToJsonString(), null, 30);
            Assert.NotNull(pending.CredentialReferences);
            var card = JsonNode.Parse(pending.ParametersJson)!;
            Assert.True((bool)card["displayTruncated"]!);
            Assert.Equal("PLC_1", (string?)card["softwarePath"]);
            var sanitized = JsonNode.Parse(CallJournalPayload.SanitizeApprovalCard(args.ToJsonString()))!;
            Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(sanitized)), (string?)card["sha256"]);
            Assert.DoesNotContain("workbench:compile", pending.ParametersJson, StringComparison.Ordinal);
        }

        private static JsonObject FilledToLimit(string tool, JsonObject args)
        {
            var rows = new JsonArray(Enumerable.Range(0, 64).Select(i => (JsonNode)new string('x', 1000)).ToArray());
            args["rows"] = rows;
            rows.Add("");
            int missing = 64 * 1024 - Encoding.UTF8.GetByteCount(args.ToJsonString());
            Assert.InRange(missing, 1, 4096);
            rows[64] = new string('x', missing);
            return args;
        }

        [Theory]
        [InlineData("WriteFixture")]
        [InlineData("RepairAndReimportPlcBlock")]
        [InlineData("ImportPlcTagTablesFromDirectory")]
        [InlineData("ExportPlcWatchTablesToDirectory")]
        [InlineData("ExportTechnologyObjectsToDirectory")]
        [InlineData("ProbeNativeCrash")]
        [InlineData("ApplyToolBatch")]
        public void Other_writes_are_not_refused_and_mark_the_shortened_array(string tool)
        {
            Assert.NotEqual("ONLINE-WRITE", ToolTaxonomy.OperationOf(tool, null).Operation);
            var args = Items("rows", 129);
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal(tool, args));
            var shown = JsonNode.Parse(PendingApproval.Create("fixture", "21", tool, args.ToJsonString(), null, 30).ParametersJson)!["rows"]!;
            AssertMarker(shown["$truncated"], 128, 129, args["rows"]);
            Assert.Equal(args["rows"]!.AsArray().Take(128).Select(row => (string?)row!["name"]),
                shown["items"]!.AsArray().Select(row => (string?)row!["name"]));
        }

        [Fact]
        public void Batch_plan_card_marks_items_past_the_limit()
        {
            var plan = Items("items", 129);
            var args = new JsonObject { ["expectedPlanHash"] = new string('a', 64), ["batchPlan"] = plan };
            var card = PendingApproval.Create("fixture", "21", "ImportPlcTagTablesFromDirectory", args.ToJsonString(), null, 30);
            var items = JsonNode.Parse(card.ParametersJson)!["batchPlan"]!["items"]!;
            AssertMarker(items["$truncated"], 128, 129, plan["items"]);
            Assert.Equal(128, items["items"]!.AsArray().Count);
        }

        [Fact]
        public void Shortened_object_and_deep_nesting_carry_markers()
        {
            var map = new JsonObject();
            for (int i = 0; i < 129; i++) map["key" + i.ToString("D3")] = i;
            JsonNode tree = new JsonObject { ["leaf"] = 1 };
            for (int i = 0; i < 16; i++) tree = new JsonObject { ["n"] = tree };
            var args = new JsonObject { ["map"] = map, ["tree"] = tree };
            var shown = JsonNode.Parse(PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30).ParametersJson)!;
            Assert.Equal(129, shown["map"]!.AsObject().Count);
            Assert.Equal(127, (int)shown["map"]!["key127"]!);
            Assert.Null(shown["map"]!["key128"]);
            AssertMarker(shown["map"]!["$truncated"], 128, 129, map);
            // Values below the review depth are already hidden by the sanitiser; the depth marker carries no hash.
            JsonNode node = shown["tree"]!;
            for (int i = 0; i < 16; i++) node = node["n"]!;
            Assert.Equal("depth", (string?)node["$truncated"]!["reason"]);
            Assert.Null(node["$truncated"]!["sha256"]);
        }

        [Fact]
        public void Staged_files_past_the_limit_use_the_array_marker()
        {
            var files = new JsonArray(Enumerable.Range(0, 200).Select(i => (JsonNode)new JsonObject {
                ["fileName"] = "Block_" + i + ".xml", ["kind"] = "plcBlock", ["content"] = "<Document>" + i + "</Document>" }).ToArray());
            var args = new JsonObject { ["files"] = files };
            var shown = JsonNode.Parse(PendingApproval.Create("fixture", "21", "StageImportFiles", args.ToJsonString(), null, 30).ParametersJson)!["files"]!;
            AssertMarker(shown["$truncated"], 128, 200, files);
            var items = shown["items"]!.AsArray();
            Assert.Equal(128, items.Count);
            Assert.Equal("Block_127.xml", (string?)items[127]!["fileName"]);
            Assert.Equal(PendingApproval.Hash("<Document>0</Document>"), (string?)items[0]!["sha256"]);
        }

        [Fact]
        public void Oversized_card_summary_carries_the_argument_sha256()
        {
            var rows = new JsonArray(Enumerable.Range(0, 128).Select(i => (JsonNode)new string('x', 600)).ToArray());
            var args = new JsonObject { ["rows"] = rows };
            var shown = JsonNode.Parse(PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30).ParametersJson)!;
            Assert.True((bool)shown["displayTruncated"]!);
            Assert.NotNull(shown["argumentByteLength"]);
            Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(args)), (string?)shown["sha256"]);
        }

        [Fact]
        public void Card_rebuilt_after_adding_output_paths_carries_the_argument_sha256()
        {
            // The arguments alone fill the card exactly; the full output path pushes it over and the card is rebuilt.
            var rows = new JsonArray(Enumerable.Range(0, 64).Select(i => (JsonNode)new string('x', 1000)).ToArray());
            var args = new JsonObject { ["exportPath"] = "card.xml", ["rows"] = rows };
            rows.Add("");
            int missing = 64 * 1024 - Encoding.UTF8.GetByteCount(args.ToJsonString());
            Assert.InRange(missing, 1, 4096);
            rows[64] = new string('x', missing);
            var shown = JsonNode.Parse(PendingApproval.Create("fixture", "21", "ExportPlcBlock", args.ToJsonString(), null, 30).ParametersJson)!;
            Assert.True((bool)shown["displayTruncated"]!);
            Assert.Null(shown["argumentByteLength"]);
            Assert.Equal(Path.GetFullPath("card.xml"), (string?)shown["exportPath"]);
            Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(args)), (string?)shown["sha256"]);
        }

        private static void AssertMarker(JsonNode? marker, int shown, int total, JsonNode? complete)
        {
            Assert.NotNull(marker);
            Assert.Equal(shown, (int)marker!["shown"]!);
            Assert.Equal(total, (int)marker["total"]!);
            Assert.Equal(PendingApproval.Hash(PendingApproval.Canonical(complete)), (string?)marker["sha256"]);
        }

        private static JsonObject Items(string parameter, int count) => new JsonObject
        {
            [parameter] = new JsonArray(Enumerable.Range(0, count)
                .Select(i => (JsonNode)new JsonObject { ["name"] = "Tag_" + i, ["value"] = i }).ToArray())
        };
    }
}
