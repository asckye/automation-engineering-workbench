using Siemens.Engineering.HW.Utilities;
using Xunit;
using Policy = TiaMcp.Adapters.Hardware.HardwareUtilityPolicy;

namespace TiaMcp.Adapters.Contracts.Tests;

// Issue #30: catalog article numbers with lower-case 'x' (PM240-2 '6SL3210-1PE21-1ULx', V21 catalog) are listed as candidates in
// the OrderNumberNotFound refusal; they are never plugged on the caller's behalf.
public sealed class HardwareArticleWildcardTests
{
    private const string Pm240 = "OrderNumber:6SL3210-1PE21-1ULx/-";

    [Theory]
    [InlineData("6SL3210-1PE21-1ULx", "6SL3210-1PE21-1UL0", true)]
    [InlineData("6SL3210-1PE21-1ULx", "6SL3210-1PE21-1UL", false)]
    [InlineData("6SL3210-1PE21-8ULx", "6SL3210-1PE21-1UL0", false)]
    [InlineData("6ES7 221-3BD30-0XB0", "6ES7221-3BD30-0XB0", true)]
    [InlineData("6ES7 221-3BD30-0XB0", "6ES7 221-3BD30-01B0", false)]
    [InlineData("1PH2092-4WG4x-xxxx", "1PH2092-4WG40-0AB2", true)]
    [InlineData("6SL3210-1PE21-1ULx", "6SL3210-1PE21-1UL-", false)]
    [InlineData("6SL3210-1PE21-1ULx", "6sl3210-1pe21-1ul0", true)]
    public void Catalog_lower_case_x_matches_one_letter_or_digit(string catalog, string requested, bool expected)
        => Assert.Equal(expected, Policy.ArticleNumberMatches(catalog, requested));

    [Fact]
    public void Wildcard_candidates_list_only_the_matching_type_identifiers()
    {
        var candidates = Policy.WildcardCandidates(CatalogRows().Select(row => (row.ArticleNumber, row.TypeIdentifier)), "6SL3210-1PE21-1UL0");
        Assert.Equal(new[] { Pm240 }, candidates);
    }

    [Theory, InlineData(""), InlineData("4.7.13")]
    public void Plug_refusal_lists_wildcard_catalog_matches_without_plugging(string version)
    {
        var (device, engine, searches) = Fixture();
        var result = engine.HardwarePlugModule("CU", "6SL3210-1PE21-1UL0", version, 3, null, dryRun: true, plugOnDevice: true);

        Assert.Equal("OrderNumberNotFound", result.Reason);
        Assert.Contains(Pm240, result.Message);
        Assert.DoesNotContain("8ULx", result.Message);
        Assert.DoesNotContain("7ULx", result.Message);
        Assert.Contains("Pass one of these TypeIdentifiers as orderNumber with version empty", result.Message);
        Assert.Equal(version.Length > 0, result.Message.Contains("not a firmware version"));
        Assert.Contains("HardwareCatalog wildcard match '6SL3210-1PE21-1UL0' -> 1 entry", result.Attempts);
        Assert.Equal(new[] { "6SL3210-1PE21-1UL0" }, searches);
        Assert.Empty(device.PlugCalls);
    }

    [Fact]
    public void Plug_refusal_without_a_wildcard_match_keeps_the_spelling_statement()
    {
        var (device, engine, _) = Fixture();
        var result = engine.HardwarePlugModule("CU", "6SL3210-1PE23-3UL0", "", 3, null, dryRun: true, plugOnDevice: true);

        Assert.Equal("OrderNumberNotFound", result.Reason);
        Assert.Contains("with its spaces (e.g. '6ES7 221-3BD30-0XB0')", result.Message);
        Assert.DoesNotContain(Pm240, result.Message);
        Assert.Contains("is answered with the matching TypeIdentifiers", result.Message);
        Assert.Contains("HardwareCatalog wildcard match '6SL3210-1PE23-3UL0' -> 0 entries", result.Attempts);
        Assert.Empty(device.PlugCalls);
    }

    [Fact]
    public void Plug_refusal_finds_the_candidate_for_a_spaced_order_number()
    {
        var (device, engine, searches) = Fixture();
        var result = engine.HardwarePlugModule("CU", "6SL3210 -1PE21-1UL0", "", 3, null, dryRun: true, plugOnDevice: true);

        Assert.Equal("OrderNumberNotFound", result.Reason);
        Assert.Contains(Pm240, result.Message);
        Assert.Equal(new[] { "6SL3210-1PE21-1UL0" }, searches);
        Assert.Contains("HardwareCatalog wildcard match '6SL3210 -1PE21-1UL0' -> 1 entry", result.Attempts);
        Assert.Empty(device.PlugCalls);
    }

    [Fact]
    public void Plug_refusal_lists_twelve_candidates_and_marks_the_rest()
    {
        var (device, engine, _) = Fixture();
        engine.CatalogSearch = (_, _) => Enumerable.Range(1, 14).Select(i => new HardwareCatalogEntry { Source = "HardwareCatalog",
            ArticleNumber = "6SL3210-1PE21-1ULx", TypeIdentifier = $"OrderNumber:6SL3210-1PE21-1ULx/V5.{i:D2}", Description = "PM240-2 FSA",
            Version = $"V5.{i:D2}" }).ToList();
        var result = engine.HardwarePlugModule("CU", "6SL3210-1PE21-1UL0", "", 3, null, dryRun: true, plugOnDevice: true);

        Assert.Equal("OrderNumberNotFound", result.Reason);
        Assert.Equal(12, result.Message.Split("OrderNumber:6SL3210-1PE21-1ULx/").Length - 1);
        Assert.Contains("OrderNumber:6SL3210-1PE21-1ULx/V5.12; .... Pass one of these", result.Message);
        Assert.DoesNotContain("/V5.13", result.Message);
        Assert.Contains("HardwareCatalog wildcard match '6SL3210-1PE21-1UL0' -> 14 entries", result.Attempts);
        Assert.Empty(device.PlugCalls);
    }

    [Fact]
    public void Plug_refusal_says_the_catalog_could_not_be_searched()
    {
        var (device, engine, _) = Fixture();
        engine.CatalogSearch = (_, _) => throw new InvalidOperationException("TIA Portal HardwareCatalog is not available.");
        var result = engine.HardwarePlugModule("CU", "6SL3210-1PE21-1UL0", "", 3, null, dryRun: true, plugOnDevice: true);

        Assert.Equal("OrderNumberNotFound", result.Reason);
        Assert.Contains("could not be searched for matching entries", result.Message);
        Assert.Contains("with its spaces (e.g. '6ES7 221-3BD30-0XB0')", result.Message);
        Assert.DoesNotContain("is answered with the matching TypeIdentifiers", result.Message);
        Assert.Contains(result.Attempts, line => line.StartsWith("HardwareCatalog wildcard match '6SL3210-1PE21-1UL0' -> catalog unavailable: ",
            StringComparison.Ordinal));
        Assert.Empty(device.PlugCalls);
    }

    private static (global::Siemens.Engineering.HW.Device Device, HardwareDeviceOperations Engine, List<string> Searches) Fixture()
    {
        var fixture = HardwareWriteFailureTests.NativeFixture();
        var device = fixture.Project.Devices.Single();
        device.Plugging = () => new global::Siemens.Engineering.HW.DeviceItem { Name = "PM" };
        var engine = fixture.Engine.HardwareDevice;
        engine.ResolveEngineeringDevice = _ => device;
        fixture.Project.HwUtilities.Add(new ModuleInformationProvider { Identifier = "ModuleInformationProvider", ModuleTypes = _ => [] });
        var searches = new List<string>();
        engine.CatalogSearch = (keyword, _) => { searches.Add(keyword); return CatalogRows(); };
        return (device, engine, searches);
    }

    // Rows as SearchHardwareCatalog returns them from the V21 catalog of the issue report (PM240-2 power modules).
    private static List<HardwareCatalogEntry> CatalogRows() =>
    [
        new() { Source = "HardwareCatalog", ArticleNumber = "6SL3210-1PE21-8ULx", TypeIdentifier = "OrderNumber:6SL3210-1PE21-8ULx/-",
            Description = "PM240-2 FSA", Version = "-" },
        new() { Source = "HardwareCatalog", ArticleNumber = "6SL3210-1PE21-1ULx", TypeIdentifier = Pm240,
            Description = "PM240-2 FSA", Version = "-" },
        new() { Source = "HardwareCatalog", ArticleNumber = "6SL3210-1PE22-7ULx", TypeIdentifier = "OrderNumber:6SL3210-1PE22-7ULx/-",
            Description = "PM240-2 FSB", Version = "-" },
    ];
}
