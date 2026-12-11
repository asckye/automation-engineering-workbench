using System;
using System.Linq;
using System.Text.Json.Nodes;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// The approval card states how much of a shortened parameter it shows, without opening the parameter details.
[Collection(WpfCollection.Name)]
public sealed class ApprovalTruncationNoteTests(WpfContext wpf)
{
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Theory]
    [InlineData(AppLanguage.Chinese, "显示 128 / 共 129 项 · sha256 0123456789ab")]
    [InlineData(AppLanguage.English, "Showing 128 of 129 items · sha256 0123456789ab")]
    public void Shortened_items_are_stated_while_details_are_collapsed(AppLanguage language, string expected)
    {
        wpf.RunWithLanguage(language, () =>
        {
            using var model = Model();
            var parameters = new JsonObject
            {
                ["onlineTarget"] = new JsonObject { ["kind"] = "physical", ["targetIpAddress"] = "192.0.2.10", ["pgPcInterface"] = "PN/IE_1" },
                ["expectedPlanHash"] = Hash,
                ["writes"] = new JsonObject
                {
                    ["$truncated"] = new JsonObject { ["shown"] = 128, ["total"] = 129, ["sha256"] = Hash },
                    ["items"] = new JsonArray(Enumerable.Range(0, 128).Select(i => (JsonNode)new JsonObject { ["name"] = "Tag_" + i }).ToArray())
                }
            };
            var row = new ApprovalRow(Request(parameters), model.CollaborationPage);
            Assert.False(row.JsonOpen);
            Assert.True(row.HasTruncation);
            Assert.Equal(expected, row.TruncationNote);
            var fields = row.DestructiveFields.ToDictionary(field => field.Key, field => field.Value);
            Assert.Equal("physical", fields[Loc.Current["Approval.TargetKind"]]);
            Assert.Equal("192.0.2.10 · PN/IE_1", fields[Loc.Current["Approval.AddressAdapter"]]);
            Assert.Equal(Hash, fields[Loc.Current["Approval.PlanHash"]]);
        });
    }

    [Theory]
    [InlineData(AppLanguage.Chinese, "参数过大，仅显示摘要 · sha256 0123456789ab")]
    [InlineData(AppLanguage.English, "Parameters too large; summary only · sha256 0123456789ab")]
    public void Whole_card_summary_is_stated(AppLanguage language, string expected)
    {
        wpf.RunWithLanguage(language, () =>
        {
            using var model = Model();
            var parameters = new JsonObject { ["displayTruncated"] = true, ["argumentByteLength"] = 70000, ["sha256"] = Hash };
            var row = new ApprovalRow(Request(parameters), model.CollaborationPage);
            Assert.True(row.HasTruncation);
            Assert.Equal(expected, row.TruncationNote);
        });
    }

    [Theory]
    [InlineData(AppLanguage.Chinese, "显示 128 / 共 129 项 · sha256 0123456789ab，另有 2 处")]
    [InlineData(AppLanguage.English, "Showing 128 of 129 items · sha256 0123456789ab and 2 more")]
    public void Several_shortened_parameters_are_counted(AppLanguage language, string expected)
    {
        wpf.RunWithLanguage(language, () =>
        {
            using var model = Model();
            JsonObject Marker() => new() { ["$truncated"] = new JsonObject { ["shown"] = 128, ["total"] = 129, ["sha256"] = Hash },
                ["items"] = new JsonArray() };
            var parameters = new JsonObject { ["writes"] = Marker(), ["values"] = Marker(),
                ["tree"] = new JsonObject { ["n"] = new JsonObject { ["$truncated"] = new JsonObject { ["reason"] = "depth" } } } };
            var row = new ApprovalRow(Request(parameters), model.CollaborationPage);
            Assert.Equal(expected, row.TruncationNote);
        });
    }

    [Theory]
    [InlineData(AppLanguage.Chinese, "深层嵌套参数未显示", "参数无法显示", "已隐藏 3 个敏感值")]
    [InlineData(AppLanguage.English, "Deeply nested parameters are not shown", "Parameters cannot be displayed", "3 sensitive values hidden")]
    public void Depth_unavailable_and_masked_values_are_stated_while_details_are_collapsed(AppLanguage language, string depth,
        string unavailable, string masked)
    {
        wpf.RunWithLanguage(language, () =>
        {
            using var model = Model();
            var deep = new ApprovalRow(Request(new JsonObject { ["tree"] = new JsonObject { ["$truncated"] = new JsonObject { ["reason"] = "depth" } },
                ["$masked"] = 3 }), model.CollaborationPage);
            Assert.False(deep.JsonOpen);
            Assert.Equal(depth, deep.TruncationNote);
            Assert.True(deep.HasMaskedValues);
            Assert.Equal(masked, deep.MaskedNote);
            var hidden = new ApprovalRow(Request(new JsonObject { ["displayUnavailable"] = true }), model.CollaborationPage);
            Assert.True(hidden.HasTruncation);
            Assert.Equal(unavailable, hidden.TruncationNote);
        });
    }

    [Theory]
    [InlineData(AppLanguage.Chinese, "已隐藏 2 个敏感值")]
    [InlineData(AppLanguage.English, "2 sensitive values hidden")]
    public void Hidden_value_count_includes_values_this_screen_masks(AppLanguage language, string expected)
    {
        wpf.RunWithLanguage(language, () =>
        {
            using var model = Model();
            // The host hid the password; this screen also hides the apiKey value. The bullet is not counted twice.
            var parameters = new JsonObject { ["$masked"] = 1, ["password"] = "••••", ["apiKey"] = "plain-fixture-value", ["note"] = "ok" };
            var row = new ApprovalRow(Request(parameters), model.CollaborationPage);
            Assert.Equal(expected, row.MaskedNote);
            Assert.DoesNotContain("plain-fixture-value", row.Parameters, StringComparison.Ordinal);
            var screenOnly = new ApprovalRow(Request(new JsonObject { ["apiKey"] = "plain-fixture-value" }), model.CollaborationPage);
            Assert.True(screenOnly.HasMaskedValues);
        });
    }

    [Fact]
    public void Escaped_caller_keys_show_no_note()
    {
        wpf.Run(() =>
        {
            using var model = Model();
            var parameters = new JsonObject { ["\\$masked"] = 99,
                ["\\$truncated"] = new JsonObject { ["shown"] = 1, ["total"] = 999, ["sha256"] = Hash } };
            var row = new ApprovalRow(Request(parameters), model.CollaborationPage);
            Assert.False(row.HasTruncation);
            Assert.False(row.HasMaskedValues);
        });
    }

    [Fact]
    public void Complete_card_has_no_truncation_note()
    {
        wpf.Run(() =>
        {
            using var model = Model();
            var row = new ApprovalRow(Request(new JsonObject { ["writes"] = new JsonArray(new JsonObject { ["name"] = "Tag_0" }) }),
                model.CollaborationPage);
            Assert.False(row.HasTruncation);
            Assert.Empty(row.TruncationNote);
        });
    }

    private static FeaturePagesViewModel Model() => new(FeaturePageFixtures.Approvals(false), new FeaturePageFixtures.Journal(),
        new FeaturePageFixtures.Audit(), new FeaturePageFixtures.Environment(), new FeaturePageFixtures.Diagnostics(), () => FeaturePageFixtures.Now);

    private static ApprovalRequest Request(JsonObject parameters) => FeaturePageFixtures.Request("truncated") with
    {
        Risk = ApprovalRisk.Destructive, RiskAction = "online", ParametersJson = parameters.ToJsonString()
    };
}
