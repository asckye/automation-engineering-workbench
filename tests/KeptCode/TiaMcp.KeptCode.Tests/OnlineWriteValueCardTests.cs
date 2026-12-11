using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Shared;
using Xunit;

namespace TiaMcp.Engine.Tests
{
    // An approved online write shows every value in full: a value the card would show only as its byte length and sha256 is refused.
    public sealed class OnlineWriteValueCardTests
    {
        [Fact]
        public void Web_write_value_longer_than_the_card_shows_is_refused()
        {
            Assert.Equal(("writes", PendingApproval.OnlineWriteLongValueMessage),
                PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", Writes(new string('x', 4097))));
            var args = Writes(new string('x', 4096));
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            Assert.Equal(new string('x', 4096), (string?)Card("WritePlcWebVars", args)["writes"]![0]!["value"]);
        }

        [Fact]
        public void Open_pipe_value_under_a_text_name_is_refused()
        {
            // WriteTag tags admit only name and value; a free-form message admits any params member.
            var args = new JsonObject { ["confirmWrite"] = true, ["dryRun"] = false, ["request"] = new JsonObject { ["message"] = "SetAlarmState",
                ["params"] = new JsonObject { ["tags"] = new JsonArray(new JsonObject { ["name"] = "Alarm_1", ["value"] = 1, ["AlarmText"] = "x" }) } } };
            Assert.Equal(("request", PendingApproval.OnlineWriteLongValueMessage), PendingApproval.OnlineWriteDisplayRefusal("InvokeUnifiedOpenPipe", args));
        }

        [Fact]
        public void Other_cards_keep_the_summary_of_a_long_value()
        {
            var args = new JsonObject { ["rows"] = new JsonArray(new string('x', 5000)) };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WriteFixture", args));
            var row = Card("WriteFixture", args)["rows"]![0]!;
            Assert.Equal(5000, (int)row["byteLength"]!);
            Assert.Equal(PendingApproval.Hash(new string('x', 5000)), (string?)row["sha256"]);
        }

        [Fact]
        public void Long_credential_parameter_is_masked_not_refused()
        {
            var args = Writes(1);
            args["password"] = new string('p', 5000);
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("WritePlcWebVars", args));
            var card = Card("WritePlcWebVars", args);
            Assert.Equal(CallJournalPayload.Hidden, (string?)card["password"]);
            Assert.Equal(1, (int)card["$masked"]!);
            Assert.DoesNotContain(new string('p', 64), card.ToJsonString(), StringComparison.Ordinal);
        }

        [Fact]
        public void Long_output_path_is_shown_in_full_and_not_refused()
        {
            // The caller's path is longer than the card summarises; the card shows its full path, which is short.
            string path = string.Concat(Enumerable.Repeat("x\\..\\", 1000)) + "snapshot.json";
            var args = new JsonObject { ["action"] = "exportSnapshot", ["exportPath"] = path };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("ManagePlcDataBlockSnapshot", args));
            Assert.Equal(Path.GetFullPath(path), (string?)Card("ManagePlcDataBlockSnapshot", args)["exportPath"]);
        }

        [Fact]
        public void Host_added_download_target_is_not_refused()
        {
            var args = new JsonObject { ["softwarePath"] = "PLC_1", ["targetIpAddress"] = "192.168.0.1", ["confirmDownload"] = true };
            Assert.Null(PendingApproval.OnlineWriteDisplayRefusal("DownloadPlc", args));
            Assert.Equal("192.168.0.1", (string?)Card("DownloadPlc", args)["onlineTarget"]!["targetIpAddress"]);
        }

        private static JsonNode Card(string tool, JsonObject args)
            => JsonNode.Parse(PendingApproval.Create("fixture", "21", tool, args.ToJsonString(), null, 30).ParametersJson)!;

        private static JsonObject Writes(params JsonNode[] values) => new JsonObject
        {
            ["writes"] = new JsonArray(values.Select((value, i) => (JsonNode)new JsonObject { ["name"] = "Tag_" + i, ["value"] = value }).ToArray())
        };
    }
}
