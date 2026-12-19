using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Tests.Shared;
using TiaMcp.Logic.Exchange;
using TiaMcp.Logic.Generation;
using Xunit;

public sealed class IoListBuilderTests
{
    private static string ImportTags => File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
        "content", "templates", "mcp-full-e2e-verify", "import", "MCP_E2E_Tags.xml"));
    private static string ExchangeTags => File.ReadAllText(TableFileTests.Fixture("tags-v21.xml"));

    private static string Readdress(string xml, params (string Name, string Address)[] tags)
    {
        var document = XDocument.Parse(xml);
        var originals = document.Descendants("SW.Tags.PlcTag").ToArray();
        for (int i = 0; i < tags.Length; i++)
        {
            var attributes = originals[i].Element("AttributeList")!;
            attributes.Element("Name")!.Value = tags[i].Name;
            attributes.Element("LogicalAddress")!.Value = tags[i].Address;
        }
        return document.ToString();
    }

    private static IoHardwareRange Module(string name, string ioType, int startByte, int lengthBits, int? slot = 2, string? orderNumber = "123")
        => new("Rack", ["Rack", name], slot, ioType, startByte, lengthBits, "ET 200SP", orderNumber, "Module:123",
            orderNumber == null ? ["OrderNumber"] : []);
    private static IoTag Tag(string name, string address, string comment = "") => new("Signals", name, "Bool", address, comment);

    // #49: the four lists stay the same, so only the summary tells a partial list from a complete one.
    [Fact]
    public void The_summary_file_tells_a_partial_list_from_a_complete_one()
    {
        IoTag[] tags = [Tag("Switch", "%I0.0")];
        var complete = IoListBuilder.Build([Module("DI", "Input", 0, 16)], tags);
        var partial = IoListBuilder.Build([Module("DI", "Input", 0, 16), Module("Unread", "Input", -1, 0)], tags);
        var files = complete.WriteFiles("en");
        var partialFiles = partial.WriteFiles("en");
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), partialFiles.Keys.Order(StringComparer.Ordinal));
        Assert.All(files, file => Assert.Equal(file.Value, partialFiles[file.Key]));

        var summary = JsonNode.Parse(complete.WriteSummary())!;
        var partialSummary = JsonNode.Parse(partial.WriteSummary())!;
        Assert.Equal("io-list.summary.json", IoList.SummaryFileName);
        Assert.Equal("""{"schemaVersion":1,"complete":true,"selectedTables":1,"readTables":1,"notRead":0,"notReadReasons":[]}""",
            summary.ToJsonString());
        Assert.Equal("{\"schemaVersion\":1,\"complete\":false,\"selectedTables\":1,\"readTables\":1,\"notRead\":1,"
            + "\"notReadReasons\":[\"hardware-address-range-invalid\"]}", partialSummary.ToJsonString());
    }

    [Fact]
    public void Rows_carry_the_slot_path_of_their_hardware_range()
    {
        var options = JsonSerializerOptions.Web;
        var input = JsonSerializer.SerializeToNode(Module("DI_1", "Input", 0, 16), options)!;
        input["slotPath"] = new JsonArray("Rack", "DI");
        var list = IoListBuilder.Build([input.Deserialize<IoHardwareRange>(options)!, Module("DO", "Output", 0, 8)],
            [Tag("Switch", "%I0.0"), Tag("Lamp", "%Q0.0")]);
        var rows = JsonSerializer.SerializeToNode(list.Rows, options)!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.True(JsonNode.DeepEquals(new JsonArray("Rack", "DI"), rows[0]!["slotPath"]));
        Assert.True(JsonNode.DeepEquals(new JsonArray(), rows[1]!["slotPath"]));
        var gap = JsonSerializer.SerializeToNode(Assert.Single(list.HardwareWithoutTags), options)!;
        Assert.False(gap["hardware"]!.AsObject().ContainsKey("slotPath"));
        var sheet = TableFile.ReadXlsx(list.WriteFiles("en")["io-list.xlsx"], "IO");
        Assert.Equal(new[] { "Station", "Slot", "Address", "Signal", "Type", "Comment", "Type name", "Order number" }, sheet.Columns);
    }

    [Fact]
    public void Aligns_all_address_widths_and_orders_rows_by_input_output_byte_and_bit()
    {
        var wide = Readdress(ImportTags, ("Long", "%QL16"), ("Double", "%QD8"), ("Word", "%IW64"), ("Byte", "%IB2"));
        var list = IoListBuilder.BuildFromExports([
            Module("Long", "Output", 16, 64), Module("Double", "Output", 8, 32), Module("Byte", "Input", 2, 8),
            Module("Word", "Input", 64, 16), Module("Unused", "Output", 64, 8), Module("DO", "Output", 0, 1), Module("DI", "Input", 0, 3)
        ], [wide, ImportTags]);

        Assert.Equal(new[] { "StartPB", "StopPB", "EStop", "Byte", "Word", "RunOut", "Double", "Long", "" }, list.Rows.Select(r => r.Signal));
        Assert.Equal(new[] { "%I0.0", "%I0.1", "%I0.2", "%IB2", "%IW64", "%Q0.0", "%QD8", "%QL16", "%Q64.0" }, list.Rows.Select(r => r.Address));
        Assert.Equal(new[] { "DI", "DI", "DI", "Byte", "Word", "DO", "Double", "Long", "Unused" }, list.Rows.Select(r => r.OwnerPath.Last()));
        var gap = Assert.Single(list.HardwareWithoutTags);
        Assert.Equal(("Output", 512L, 8L), (gap.Range.IoType, gap.Range.StartBit, gap.Range.LengthBits));
        Assert.Empty(list.AddressConflicts);
        Assert.Empty(list.TagsWithoutHardware);
        Assert.Equal(8, list.Counts["alignedTags"]);
        Assert.Equal("", list.CommentCulture);
    }

    [Fact]
    public void Reports_both_sides_and_exact_overlap_for_aliases_and_hardware()
    {
        var exports = Readdress(ImportTags, ("Word", "%IW64"), ("Alias", "%I64.0"), ("Tail", "%IB66"), ("Output", "%Q64.0"));
        var list = IoListBuilder.BuildFromExports([
            Module("Second", "Input", 65, 16), Module("DO", "Output", 64, 8), Module("First", "Input", 64, 16)
        ], [exports]);

        Assert.Equal(3, list.AddressConflicts.Count);
        var tags = Assert.Single(list.AddressConflicts, c => c.Kind == "tag");
        Assert.Equal(new[] { "MCP_E2E/Alias", "MCP_E2E/Word" }, new[] { tags.Left, tags.Right }.Order(StringComparer.Ordinal));
        Assert.NotNull(tags.Overlap);
        Assert.Equal(("Input", 512L, 1L), (tags.Overlap.IoType, tags.Overlap.StartBit, tags.Overlap.LengthBits));
        var hardware = Assert.Single(list.AddressConflicts, c => c.Kind == "hardware");
        Assert.Equal(("Rack/First", "Rack/Second"), (hardware.Left, hardware.Right));
        Assert.NotNull(hardware.Overlap);
        Assert.Equal(("Input", 520L, 8L), (hardware.Overlap.IoType, hardware.Overlap.StartBit, hardware.Overlap.LengthBits));
        var boundary = Assert.Single(list.AddressConflicts, c => c.Kind == "boundary");
        Assert.Equal(("MCP_E2E/Word", "Rack/First, Rack/Second"), (boundary.Left, boundary.Right));
        Assert.Empty(Assert.Single(list.Rows, r => r.Signal == "Word").OwnerPath);
        Assert.Equal(4, list.Rows.Count);
        Assert.Empty(list.HardwareWithoutTags);
    }

    [Fact]
    public void An_ambiguous_tag_has_one_row_and_the_conflict_identifies_both_possible_owners()
    {
        var first = Module("First", "Input", int.MaxValue, 3);
        var second = Module("Second", "Input", int.MaxValue, 8);
        var list = IoListBuilder.Build([second, first], [Tag("Switch", "%I2147483647.2")]);
        var row = Assert.Single(list.Rows);
        Assert.Equal("Switch", row.Signal);
        Assert.Empty(row.OwnerPath);
        Assert.Null(row.Slot);
        Assert.Equal(("ambiguous", "ambiguous", "ambiguous"), (row.Station, row.TypeName, row.OrderNumber));
        foreach (var (language, marker) in new[] { ("zh-CN", "\u5f52\u5c5e\u4e0d\u660e"), ("en", "ambiguous") })
        {
            var cells = Assert.Single(TableFile.ReadXlsx(list.WriteFiles(language)["io-list.xlsx"], "IO").Rows);
            Assert.Equal(new[] { marker, marker, "%I2147483647.2", "Switch", "Bool", "", marker, marker }, cells);
        }
        Assert.Empty(list.NotRead);
        Assert.Empty(list.HardwareWithoutTags);
        Assert.Empty(list.TagsWithoutHardware);
        var conflict = Assert.Single(list.AddressConflicts);
        Assert.Equal(("Rack/First", "Rack/Second"), (conflict.Left, conflict.Right));
        Assert.NotNull(conflict.Overlap);
        Assert.Equal((long)int.MaxValue * 8, conflict.Overlap.StartBit);
        Assert.Equal(3, conflict.Overlap.LengthBits);
    }

    [Fact]
    public void Reports_untouched_bytes_and_the_exact_end_of_a_packed_range()
    {
        var list = IoListBuilder.Build([Module("Packed", "Input", 0, 35), Module("Short", "Output", 4, 8)], [
            Tag("Later", "%I1.5"), Tag("Earlier", "%I1.4"), Tag("Outside", "%I6.0"), Tag("Straddles", "%QW4")
        ]);
        Assert.Equal(new[] { "Earlier", "Later", "Straddles" }, list.Rows.Where(r => r.Signal.Length > 0).Select(r => r.Signal));
        Assert.Equal(new[] { "Rack", "Short" }, Assert.Single(list.Rows, r => r.Signal == "").OwnerPath);
        Assert.Equal("ambiguous", Assert.Single(list.Rows, r => r.Signal == "Straddles").Station);
        var conflict = Assert.Single(list.AddressConflicts);
        Assert.Equal(("boundary", "Signals/Straddles", "Rack/Short"), (conflict.Kind, conflict.Left, conflict.Right));
        Assert.NotNull(conflict.Overlap);
        Assert.Equal((32L, 8L), (conflict.Overlap.StartBit, conflict.Overlap.LengthBits));
        Assert.Equal(new[] { (0L, 8L), (16L, 19L) }, list.HardwareWithoutTags.Select(g => (g.Range.StartBit, g.Range.LengthBits)));
        Assert.All(list.HardwareWithoutTags, g => Assert.Equal("Packed", g.Hardware.OwnerPath.Last()));
        Assert.Equal("Outside", Assert.Single(list.TagsWithoutHardware).Name);
    }

    [Fact]
    public void A_word_crossing_adjacent_input_modules_keeps_the_tag_and_both_modules()
    {
        var list = IoListBuilder.Build([Module("A", "Input", 0, 8), Module("B", "Input", 1, 8)], [Tag("Word", "%IW0")]);
        var word = Assert.Single(list.Rows, r => r.Signal == "Word");
        Assert.Equal("ambiguous", word.Station);
        Assert.Empty(word.OwnerPath);
        Assert.Equal(new[] { "A", "B" }, list.Rows.Where(r => r.Signal == "").Select(r => r.OwnerPath.Last()));
        Assert.Empty(list.TagsWithoutHardware);
        Assert.Empty(list.HardwareWithoutTags);
        Assert.Empty(list.NotRead);
        var conflict = Assert.Single(list.AddressConflicts);
        Assert.Equal(("boundary", "Signals/Word", "Rack/A, Rack/B"), (conflict.Kind, conflict.Left, conflict.Right));
        Assert.Equal("crosses module boundary", conflict.Reason);
        Assert.Equal(new[] { ("Rack/A", 0L, 8L), ("Rack/B", 8L, 8L) },
            conflict.CoveredModules.Select(m => (m.Module, m.Range.StartBit, m.Range.LengthBits)));
        Assert.NotNull(conflict.Overlap);
        Assert.Equal((0L, 16L), (conflict.Overlap.StartBit, conflict.Overlap.LengthBits));
        var csv = TableFile.ReadCsv(list.WriteFiles("en")["address-conflicts.csv"]);
        Assert.Equal(new[] { "First item", "Second item", "Reason", "First bit address", "Last bit address" }, csv.Columns.Skip(1));
        Assert.Equal(new[] { "boundary", "Signals/Word", "Rack/A", "crosses module boundary", "%I0.0", "%I0.7" }, csv.Rows[0]);
        Assert.Equal(new[] { "boundary", "Signals/Word", "Rack/B", "crosses module boundary", "%I1.0", "%I1.7" }, csv.Rows[1]);
        Assert.Equal(2, csv.Rows.Count);
    }

    [Fact]
    public void Disjoint_modules_report_only_the_intersecting_bits_of_a_boundary_tag()
    {
        var list = IoListBuilder.Build([Module("B", "Input", 3, 3), Module("A", "Input", 1, 8)], [Tag("Wide", "%ID0")]);
        var conflict = Assert.Single(list.AddressConflicts);
        Assert.Equal(("Signals/Wide", "Rack/A, Rack/B"), (conflict.Left, conflict.Right));
        Assert.Null(conflict.Overlap);
        var conflicts = TableFile.ReadCsv(list.WriteFiles("en")["address-conflicts.csv"]);
        Assert.Equal(new[] { "%I1.0", "%I1.7" }, conflicts.Rows[0].TakeLast(2));
        Assert.Equal(new[] { "%I3.0", "%I3.2" }, conflicts.Rows[1].TakeLast(2));
        Assert.Empty(list.TagsWithoutHardware);
    }

    [Fact]
    public void Non_io_hardware_is_counted_separately_from_invalid_io_and_unread_attributes()
    {
        var list = IoListBuilder.Build([Module("Skip", "Diagnostic", -1, 0, orderNumber: null), Module("None", "None", 2, 8),
            Module("Invalid", "Output", 0, 0), Module("DI", "Input", 0, 8)], [Tag("Switch", "%I0.0")]);
        Assert.Equal(4, list.Counts["hardwareRanges"]);
        Assert.Equal(2, list.Counts["nonIoHardwareRanges"]);
        Assert.Equal("Rack/Invalid", Assert.Single(list.NotRead).Item);
        Assert.Equal("Switch", Assert.Single(list.Rows).Signal);
        Assert.Empty(list.HardwareWithoutTags);
        Assert.Empty(list.AddressConflicts);
    }

    [Fact]
    public void Only_tags_from_an_export_count_towards_tags_and_not_io()
    {
        var list = IoListBuilder.BuildFromExports([], [Readdress(ExchangeTags, ("Input", "%I0.0"))]);
        Assert.Equal(2, list.Counts["tags"]);
        Assert.Equal(1, list.Counts["notIo"]);
        Assert.Equal("Input", Assert.Single(list.TagsWithoutHardware).Name);
        Assert.Empty(list.NotRead);
    }

    [Fact]
    public void Separates_non_io_and_unrecognised_io_and_preserves_generation_errors()
    {
        var unknown = Readdress(ImportTags, ("Unknown", "%IX0.3"), ("Peripheral", "%Q0.1:P"), ("Overflow", "%IB2147483648"), ("DataBlock", "%DB1.DBX0.0"));
        var list = IoListBuilder.BuildFromExports([], [ExchangeTags, unknown]);
        Assert.Equal(3, list.Counts["notIo"]);
        Assert.Equal(6, list.Counts["tags"]);
        Assert.Equal(3, list.NotRead.Count);
        Assert.Equal(new[] { "%IB2147483648", "%IX0.3", "%Q0.1:P" }, list.NotRead.Select(n => n.Address).Order(StringComparer.Ordinal));
        Assert.All(list.NotRead, n => Assert.Equal("address not recognised", n.Reason));
        Assert.Contains(list.NotRead, n => n.Item == "MCP_E2E/Unknown");
        Assert.Empty(list.Rows);
        Assert.Empty(list.TagsWithoutHardware);
        Assert.Equal("/address: io-address: Use an absolute I/Q bit, byte, word, double word or long word address.",
            Assert.Throws<GenerationValidationException>(() => IoAddress.Parse("%IX0.3")).Message);
        Assert.Equal("/address: range: IO byte address exceeds Int32.",
            Assert.Throws<GenerationValidationException>(() => IoAddress.Parse("%IB2147483648")).Message);
    }

    [Theory]
    [InlineData("", "en-US", "Motor run")]
    [InlineData("zh-CN", "zh-CN", "\u7535\u673a\u8fd0\u884c")]
    [InlineData("fr-FR", "fr-FR", "")]
    public void Selects_one_comment_culture_across_exported_tables(string requested, string expected, string comment)
    {
        var xml = Readdress(ExchangeTags, ("Motor", "%I4.1"));
        var list = IoListBuilder.BuildFromExports([Module("Rack input", "Input", 4, 2)], [ImportTags, xml], requested);
        var row = Assert.Single(list.Rows);
        Assert.Equal(("Motor", "Bool", comment), (row.Signal, row.DataType, row.Comment));
        Assert.Equal(expected, list.CommentCulture);
        Assert.Equal(1, list.Counts["notIo"]);
        Assert.Equal(6, list.Counts["tags"]);
        Assert.Equal(4, list.TagsWithoutHardware.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("en")]
    public void Writes_localized_workbook_and_three_guarded_csv_lists(string? language)
    {
        var list = IoListBuilder.Build([Module("Input", "Input", 0, 16, orderNumber: null)], [
            Tag("Switch", "%I0.0", "=1+1"), Tag("Alias", "%I0.0"), Tag("Unmatched", "%Q0.0", "=2+2")
        ]);
        var files = language == null ? list.WriteFiles() : list.WriteFiles(language);
        Assert.Equal(4, files.Count);
        var sheet = TableFile.ReadXlsx(files["io-list.xlsx"], "IO");
        string[] headers = language == null
            ? ["\u7ad9", "\u69fd", "\u5730\u5740", "\u4fe1\u53f7", "\u7c7b\u578b", "\u6ce8\u91ca", "\u578b\u53f7", "\u8ba2\u8d27\u53f7"]
            : ["Station", "Slot", "Address", "Signal", "Type", "Comment", "Type name", "Order number"];
        Assert.Equal(headers, sheet.Columns);
        Assert.Equal(2, sheet.Rows.Count);
        Assert.Equal(new[] { "Rack", "2", "%I0.0", "Switch", "Bool", "=1+1", "ET 200SP", language == null ? "\u672a\u8bfb\u5230" : "not read" },
            Assert.Single(sheet.Rows, r => r[3] == "Switch"));
        Assert.All(list.Rows, r => Assert.Equal("notRead", r.OrderNumber));
        var failure = Assert.Single(list.NotRead);
        Assert.Equal("Rack/Input", failure.Item);
        Assert.Contains("OrderNumber", failure.Reason);
        var conflicts = TableFile.ReadCsv(files["address-conflicts.csv"]);
        Assert.Equal(language == null ? "\u7c7b\u522b" : "Kind", conflicts.Columns[0]);
        Assert.Equal(new[] { "%I0.0", "%I0.0" }, Assert.Single(conflicts.Rows).TakeLast(2));
        var unmatched = TableFile.ReadCsv(files["tags-without-hardware.csv"], formulaGuard: false);
        Assert.Equal(language == null ? "\u53d8\u91cf\u8868" : "Tag table", unmatched.Columns[0]);
        Assert.Equal(new[] { "Signals", "%Q0.0", "Unmatched", "Bool", "'=2+2" }, Assert.Single(unmatched.Rows));
        var gaps = TableFile.ReadCsv(files["hardware-without-tags.csv"]);
        Assert.Equal(headers[0], gaps.Columns[0]);
        Assert.Equal(new[] { "%I1.0", "%I1.7" }, Assert.Single(gaps.Rows).TakeLast(2));
    }
}
