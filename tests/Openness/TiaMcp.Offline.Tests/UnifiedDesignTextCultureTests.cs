using System;
using System.Globalization;
using System.Linq;
using TiaMcp.Adapters.Native.Hmi;
using Xunit;
using DesignItem = TiaMcp.Adapters.Native.Hmi.HmiObject;

namespace TiaMcp.Offline.Tests;

// Issue #28: the text language is resolved and checked before any screen item is created.
public sealed class UnifiedDesignTextCultureTests
{
    [Fact]
    public void Omitted_culture_resolves_to_the_project_editing_language()
    {
        var plan = UnifiedMultilingualText.PlanTextCultures(new Project("en-US", "en-US"), new[] { Item("Label", text: "Ready") });
        Assert.Equal((0, "en-US", (string?)null), Assert.Single(plan));
    }

    [Fact]
    public void Explicit_culture_outside_the_active_languages_is_an_error_naming_both()
    {
        var plan = UnifiedMultilingualText.PlanTextCultures(new Project("en-US", "en-US"),
            new[] { Item("Label", text: "启动", culture: "zh-CN") });
        var row = Assert.Single(plan);
        Assert.Equal("zh-CN", row.Culture);
        Assert.Equal("target language not found: zh-CN; active project languages: en-US", row.Error);

        var german = UnifiedMultilingualText.PlanTextCultures(new Project("en-US", "de-DE", "en-US"),
            new[] { Item("Label", text: "Start", culture: "de-DE") });
        Assert.Equal((0, "de-DE", (string?)null), Assert.Single(german));
    }

    [Fact]
    public void Invalid_culture_name_is_an_error_and_items_without_text_are_not_planned()
    {
        var plan = UnifiedMultilingualText.PlanTextCultures(new Project("en-US", "en-US"),
            new[] { Item("Box"), Item("Label", text: "x", culture: "not a culture!") });
        Assert.Equal((0, (string?)null, (string?)null), plan[0]);
        Assert.StartsWith("culture is not a valid culture name: not a culture!", plan[1].Error);
    }

    [Fact]
    public void Non_string_culture_is_an_item_error_not_the_default()
    {
        var item = Item("Label", text: "x");
        item["culture"] = 123;
        var row = Assert.Single(UnifiedMultilingualText.PlanTextCultures(new Project("en-US", "en-US"), new[] { item }));
        Assert.Null(row.Culture);
        Assert.StartsWith("culture is not a valid culture name: 123", row.Error);
    }

    [Fact]
    public void Language_settings_are_read_once_and_only_when_an_item_has_text()
    {
        var project = new Project("en-US", "en-US");
        UnifiedMultilingualText.PlanTextCultures(project, new[] { Item("Box"), Item("Lamp") });
        Assert.Equal(0, project.SettingsReads);

        UnifiedMultilingualText.PlanTextCultures(project, new[] { Item("A", text: "a"), Item("B", text: "b"), Item("C", text: "c", culture: "en-US") });
        Assert.Equal(1, project.SettingsReads);
    }

    [Fact]
    public void V4_text_request_without_culture_does_not_assume_a_default_and_invalid_names_still_fail()
    {
        Assert.Null(new TiaMcp.Logic.V4.Hmi.UnifiedTextItem("A", text: "A").Culture);
        Assert.ThrowsAny<CultureNotFoundException>(() => new TiaMcp.Logic.V4.Hmi.UnifiedTextItem("A", text: "A", culture: "not a culture!"));
    }

    private static DesignItem Item(string name, string? text = null, string? culture = null)
    {
        var item = new DesignItem { ["name"] = name, ["type"] = "Text" };
        if (text != null) item["text"] = text;
        if (culture != null) item["culture"] = culture;
        return item;
    }

    public sealed class Project(string editing, params string[] active)
    {
        private readonly Settings settings = new(editing, active);
        public int SettingsReads { get; private set; }
        public Settings LanguageSettings { get { SettingsReads++; return settings; } }
    }

    public sealed class Settings(string editing, string[] active)
    {
        public Language EditingLanguage { get; } = new(editing);
        public Language[] ActiveLanguages { get; } = active.Select(culture => new Language(culture)).ToArray();
    }

    public sealed class Language(string culture) { public CultureInfo Culture { get; } = CultureInfo.GetCultureInfo(culture); }
}
