using System.Text;
using System.Text.Json.Nodes;
using System.Reflection;
using Siemens.Engineering;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

public sealed class PortalDialogTests
{
    public static IEnumerable<object[]> NativeConfirmations()
    {
        foreach (string release in new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" })
            foreach (var row in new[] {
                (ConfirmationChoices.Ok, ConfirmationResult.Ok, true),
                (ConfirmationChoices.Yes | ConfirmationChoices.No, ConfirmationResult.No, true),
                (ConfirmationChoices.Yes, ConfirmationResult.None, false) })
                yield return new object[] { release, row.Item1, row.Item2, row.Item3 };
    }

    [Theory, MemberData(nameof(NativeConfirmations))]
    public void OnPortalConfirmation_answers_on_the_callback_thread_without_Openness_calls(
        string release, ConfirmationChoices choices, ConfirmationResult answer, bool handled)
    {
        var engine = new PlcFoundationEngine(release);
        engine.ClearCalls();
        engine.Connection.EngineeringCall = () => throw new InvalidOperationException("Confirmation called Openness.");
        var args = new ConfirmationEventArgs { Choices = choices, Caption = "Confirm", Text = "Choose", DetailText = "Detail" };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var handler = typeof(PlcFoundationEngine).GetMethod("OnPortalConfirmation", flags);
        Assert.NotNull(handler);
        handler.Invoke(engine, new object[] { engine.Connection, args });
        Assert.Equal(answer, args.Result);
        Assert.Equal(handled, args.IsHandled);
        Assert.Empty(engine.NativeCalls);
        var records = (List<Dictionary<string, object?>>)typeof(PlcFoundationEngine).GetField("portalDialogs", flags)!.GetValue(engine)!;
        var record = Assert.Single(PortalDialogPolicy.Snapshot(records));
        Assert.Equal(handled ? answer.ToString() : "unanswered", record["answer"]);
        Assert.Equal("Choose", record["text"]);
    }

    [Theory]
    [InlineData(new[] { "Ok" }, "Ok")]
    [InlineData(new[] { "Yes" }, null)]
    [InlineData(new[] { "Yes", "No" }, "No")]
    [InlineData(new[] { "Ok", "Cancel" }, "Cancel")]
    [InlineData(new[] { "Yes", "YesToAll" }, null)]
    [InlineData(new[] { "Yes", "Ok" }, null)]
    [InlineData(new string[0], null)]
    [InlineData(new[] { "Abort", "No" }, "Abort")]
    [InlineData(new[] { "YesToAll", "NoToAll" }, "NoToAll")]
    public void Confirmation_applies_the_approved_answer(string[] choices, string? answer)
    {
        Assert.Equal(answer, PortalDialogPolicy.Answer(choices));
        Assert.DoesNotContain(PortalDialogPolicy.Answer(choices), new[] { "Yes", "YesToAll" });
    }

    [Fact]
    public void Report_preserves_a_64_character_Chinese_caption()
    {
        string caption = string.Concat(Enumerable.Repeat("中文", 32));
        string longField = new string('文', 2048);
        string line = PortalDialogPolicy.Report(new Dictionary<string, object?> {
            ["caption"] = caption, ["event"] = longField, ["utc"] = longField, ["text"] = longField,
            ["detailText"] = longField, ["answer"] = longField, ["rule"] = longField,
            ["choices"] = Enumerable.Repeat(longField, 9).ToArray()
        });
        Assert.Equal(caption, (string?)JsonNode.Parse(line["TIA_MCP_DIALOG ".Length..])!["caption"]);
        Assert.True(Encoding.UTF8.GetByteCount(line) <= 2048);
    }

    [Fact]
    public void Report_preserves_ordinary_English_text_and_detail_when_the_line_fits()
    {
        string text = string.Concat(Enumerable.Repeat("Select a project to open. ", 20));
        string detail = string.Concat(Enumerable.Repeat("Check the selected path. ", 20));
        var record = new Dictionary<string, object?> { ["caption"] = "Open project", ["text"] = text, ["detailText"] = detail };
        var body = JsonNode.Parse(PortalDialogPolicy.Report(record)["TIA_MCP_DIALOG ".Length..])!;
        Assert.Equal(text, (string?)body["text"]);
        Assert.Equal(detail, (string?)body["detailText"]);

        record["detailText"] = new string('d', 2048);
        var limited = PortalDialogPolicy.Report(record);
        body = JsonNode.Parse(limited["TIA_MCP_DIALOG ".Length..])!;
        Assert.Equal(text, (string?)body["text"]);
        Assert.InRange(((string)body["detailText"]!).Length, 1, 2047);
        Assert.Equal(2048, Encoding.UTF8.GetByteCount(limited));
    }

    [Theory]
    [InlineData(ConfirmationChoices.Ok, "acknowledge Ok-only confirmation")]
    [InlineData(ConfirmationChoices.Yes | ConfirmationChoices.No, "refused by default; no approved plan answers TIA confirmations")]
    [InlineData(ConfirmationChoices.Yes, "no refusing choice offered; a person answers in TIA")]
    public void Report_preserves_each_native_confirmation_rule(ConfirmationChoices choices, string rule)
    {
        var engine = new PlcFoundationEngine("21");
        var args = new ConfirmationEventArgs { Choices = choices, Caption = new string('c', 2048), Text = new string('t', 2048) };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(PlcFoundationEngine).GetMethod("OnPortalConfirmation", flags)!.Invoke(engine, new object[] { engine.Connection, args });
        var records = (List<Dictionary<string, object?>>)typeof(PlcFoundationEngine).GetField("portalDialogs", flags)!.GetValue(engine)!;
        var line = PortalDialogPolicy.Report(Assert.Single(records));
        Assert.Equal(rule, (string?)JsonNode.Parse(line["TIA_MCP_DIALOG ".Length..])!["rule"]);
        Assert.True(Encoding.UTF8.GetByteCount(line) <= 2048);
    }

    [Fact]
    public void Notification_is_marked_handled()
    {
        var records = new List<Dictionary<string, object?>>();
        var args = new NotificationEventArgs { Caption = "Notice", Text = "Exported", DetailText = "Detail" };
        PortalDialogHandlers.Notification(args, records);
        Assert.True(args.IsHandled);
        var record = Assert.Single(records);
        Assert.Equal("Notification", record["event"]);
        Assert.Equal("Exported", record["text"]);
        Assert.Equal("handled", record["answer"]);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("中文\r\n\"\\\u0001")]
    [InlineData("😀")]
    public void Dialog_report_is_one_valid_json_line_under_two_KiB(string fragment)
    {
        string large = string.Concat(Enumerable.Repeat(fragment, 2048));
        var record = new Dictionary<string, object?> { ["event"] = "Confirmation", ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["caption"] = large, ["text"] = large, ["detailText"] = large, ["answer"] = "unanswered", ["rule"] = large,
            ["choices"] = new[] { "Ok", "Cancel", "Abort", "No", "NoToAll", "Yes", "YesToAll", "Retry", "Ignore" } };
        string line = PortalDialogPolicy.Report(record);
        Assert.StartsWith("TIA_MCP_DIALOG ", line);
        Assert.True(Encoding.UTF8.GetByteCount(line) <= 2048);
        Assert.DoesNotContain('\n', line);
        var body = JsonNode.Parse(line["TIA_MCP_DIALOG ".Length..])!;
        Assert.Equal("unanswered", (string?)body["answer"]);
        Assert.Equal("Confirmation", (string?)body["event"]);
        Assert.Equal(9, body["choices"]!.AsArray().Count);
        Assert.NotEmpty((string)body["text"]!);
    }
}
