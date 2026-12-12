using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.Exchange;
using Xunit;

public sealed class DataBlockLayoutExchangeTests
{
    private static XDocument Fixture(string name) => XDocument.Load(TableFileTests.Fixture(name));
    private readonly JsonObject data = new();

    private TableData Build(XDocument db, params XDocument[] exports)
        => DataBlockLayoutExchange.ToTable(db, () => exports, data);

    private static XElement[] Members(XDocument doc) => doc.Descendants().Where(e => e.Name.LocalName == "Member").ToArray();

    private static XDocument OneMember(string type)
    {
        var db = Fixture("db-layout-variant.xml");
        Members(db).Single().SetAttributeValue("Datatype", type);
        return db;
    }

    [Theory]
    [InlineData("db-layout-nested-v14sp1.xml")]
    [InlineData("db-layout-nested-v21.xml")]
    public void Nested_arrays_report_unread_start_values_and_keep_computed_offsets(string fixture)
    {
        var db = Fixture(fixture);
        var rows = Build(db).Rows.ToDictionary(r => r[0]);
        var expectedPaths = new List<string>();
        for (int outer = 1; outer <= 2; outer++)
        {
            string record = $"\"Nested\".Arr[{outer}]";
            Assert.Equal(outer == 1 ? "7" : "8", rows[record + ".Count"][6]);
            Assert.Equal("", rows[record + ".Inner"][6]);
            expectedPaths.Add(record + ".Inner");
            for (int inner = 2; inner <= 3; inner++)
            {
                string path = record + $".Inner[{inner}]";
                int offset = 6 * (outer - 1) + 2 * (inner - 1);
                Assert.Equal($"DB5.DBW{offset}", rows[path][1]);
                Assert.Equal("", rows[path][6]);
            }
        }
        var gaps = data["notRead"]!.AsArray();
        Assert.Equal(expectedPaths, gaps.Select(item => (string?)item!["name"]));
        Assert.All(gaps, item => Assert.Equal("nested array index format unconfirmed", (string?)item!["reason"]));
        Assert.Equal("DB5.DBW12", rows["\"Nested\".Tail"][1]);
        Assert.Equal(14, (int?)data["layout"]?["sizeBytes"]);
        var count = Members(db).Single(e => (string?)e.Attribute("Name") == "Count");
        count.Descendants().First(e => (string?)e.Attribute("Name") == "Offset").Value = "99";
        Assert.Contains("compiled Offset 99", Assert.Throws<ArgumentException>(() => Build(db)).Message);
    }

    [Theory]
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Offline, false)]
    [InlineData(FileAttributes.Directory | FileAttributes.ReparsePoint, true)]
    [InlineData(FileAttributes.Directory, false)]
    public void Search_excludes_reparse_directories_and_admits_placeholder_files(FileAttributes attributes, bool excluded)
        => Assert.Equal(excluded, DataBlockLayoutFiles.IsReparseDirectory(attributes));

    [Fact]
    public void Search_enumerates_a_root_junction_and_skips_it_as_a_child()
    {
        var root = Directory.CreateTempSubdirectory("layout-junction-");
        var target = root.CreateSubdirectory("Target");
        string link = Path.Combine(root.FullName, "Link");
        string[] Read(string directory) => DataBlockLayoutFiles.Read(directory, true, (path, _) => path,
            () => throw new InvalidOperationException("Unexpected search limit.")).ToArray();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c mklink /J Link Target")
                    { WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true };
                using var process = System.Diagnostics.Process.Start(start)!;
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(link, target.FullName);
            string xml = Path.Combine(target.FullName, "motor.xml");
            File.WriteAllText(xml, "<Document/>");
            Assert.Equal(Path.Combine(link, "motor.xml"), Assert.Single(Read(link)));
            Assert.Equal(xml, Assert.Single(Read(root.FullName)));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            root.Delete(true);
        }
    }

    [Fact]
    public void Nested_array_of_udt_does_not_inherit_a_leaf_start_value()
    {
        var db = OneMember("Array[1..1] of Struct");
        var outer = Members(db).Single();
        outer.Add(new XElement(outer.Name, new XAttribute("Name", "Inner"), new XAttribute("Datatype", "Array[2..2] of \"MotorType\"")));
        var udt = Fixture("udt-motortype.xml");
        var speed = Members(udt).Single(e => (string?)e.Attribute("Name") == "Speed");
        speed.Add(new XElement(speed.Name.Namespace + "StartValue", "42"));
        var rows = Build(db, udt).Rows;
        var leaf = Assert.Single(rows, r => r[0].EndsWith(".Inner[2].Speed", StringComparison.Ordinal));
        Assert.Equal("DB10.DBW2", leaf[1]);
        Assert.Equal("", leaf[6]);
        var gap = Assert.Single(data["notRead"]!.AsArray());
        Assert.Equal("\"DB_Layout\".Value[1].Inner", (string?)gap!["name"]);
        Assert.Equal("nested array index format unconfirmed", (string?)gap["reason"]);
    }

    [Fact]
    public void Unreferenced_duplicate_types_do_not_refuse_a_table_and_case_remains_significant()
    {
        var udt = Fixture("udt-motortype.xml");
        Assert.Single(Build(OneMember("Int"), udt, udt).Rows);
        Assert.Throws<ArgumentException>(() => Build(OneMember("\"motortype\""), udt, udt));
        var gap = Assert.Single(data["notRead"]!.AsArray());
        Assert.Equal("motortype", (string?)gap!["name"]);
        Assert.Equal("UDT export missing", (string?)gap["reason"]);
    }

    [Fact]
    public void Standard_db_offsets_match_the_hand_computed_table()
    {
        var db = Fixture("db-layout.xml");
        db.Descendants("AttributeList").First().Add(new XElement("LibraryTypeGuid", Guid.Empty));
        var table = Build(db, Fixture("udt-motortype.xml"));
        var rows = table.Rows.ToDictionary(r => r[0]);
        void Row(string path, int offset, string bit, int bits, string address)
        {
            var row = rows["\"DB_Layout\"." + path];
            Assert.Equal(new[] { address, offset.ToString(CultureInfo.InvariantCulture), bit, bits.ToString(CultureInfo.InvariantCulture) },
                row.Skip(1).Take(4));
        }
        Row("B0", 0, "0", 1, "DB10.DBX0.0"); Row("B1", 0, "1", 1, "DB10.DBX0.1"); Row("By", 1, "", 8, "DB10.DBB1");
        Row("I", 2, "", 16, "DB10.DBW2"); Row("B2", 4, "0", 1, "DB10.DBX4.0"); Row("Ch", 5, "", 8, "DB10.DBB5");
        Row("R", 6, "", 32, "DB10.DBD6"); Row("S", 10, "", 176, "P#DB10.DBX10.0 BYTE 22");
        Row("Arr", 32, "", 128, "P#DB10.DBX32.0 BYTE 16");
        for (int i = 0; i < 4; i++)
        {
            int start = 32 + 4 * i;
            Row($"Arr[{i}]", start, "", 32, $"P#DB10.DBX{start}.0 BYTE 4");
            Row($"Arr[{i}].Flag", start, "0", 1, $"DB10.DBX{start}.0");
            Row($"Arr[{i}].Val", start + 2, "", 16, $"DB10.DBW{start + 2}");
        }
        Row("Bits", 48, "", 16, "P#DB10.DBX48.0 BYTE 2");
        for (int i = 0; i < 10; i++)
            Row($"Bits[{i}]", 48 + i / 8, (i % 8).ToString(CultureInfo.InvariantCulture), 1, $"DB10.DBX{48 + i / 8}.{i % 8}");
        Row("M", 50, "", 32, "P#DB10.DBX50.0 BYTE 4"); Row("M.Run", 50, "0", 1, "DB10.DBX50.0"); Row("M.Speed", 52, "", 16, "DB10.DBW52");
        Row("T", 54, "", 96, "P#DB10.DBX54.0 BYTE 12"); Row("W", 66, "", 192, "P#DB10.DBX66.0 BYTE 24");
        Row("D", 90, "", 32, "DB10.DBD90"); Row("Tail", 94, "0", 1, "DB10.DBX94.0");
        Assert.Equal(39, rows.Count);
        Assert.Equal("true", table.Rows[0][6]); Assert.Equal("First bit", table.Rows[0][7]);
        Assert.Equal("en-US", (string?)data["commentCulture"]);
        Assert.Equal(96, (int?)data["layout"]?["sizeBytes"]); Assert.Equal(10, (int?)data["layout"]?["dbNumber"]);
        Assert.Equal("DB_Layout", (string?)data["layout"]?["dbName"]); Assert.Equal("Standard", (string?)data["layout"]?["memoryLayout"]);
        Assert.Equal("MotorType", (string?)Assert.Single(data["layout"]!["udtsUsed"]!.AsArray()));
        Assert.Empty(data["notRead"]!.AsArray());
    }

    [Fact]
    public void Compiled_v14sp1_offsets_agree()
    {
        var db = Fixture("compiled-udt-db.xml");
        var udt = Fixture("compiled-udt-declaration.xml");
        var rows = Build(db, udt).Rows.ToDictionary(r => r[0]);
        static int Offset(XElement member) => (int)member.Elements().Single(e => e.Name.LocalName == "AttributeList")
            .Elements().Single(e => (string?)e.Attribute("Name") == "Offset");
        foreach (var member in Members(db))
        {
            string path = string.Join(".", member.AncestorsAndSelf().Reverse().Where(e => e.Name.LocalName == "Member")
                .Select(e => (string?)e.Attribute("Name")));
            Assert.Equal(Offset(member).ToString(CultureInfo.InvariantCulture), rows["\"MCP_RC_DB\"." + path][2]);
        }
        foreach (var member in Members(udt))
            Assert.Equal(Offset(member) + 2, int.Parse(rows["\"MCP_RC_DB\".Motor." + (string?)member.Attribute("Name")][2], CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Conflicting_compiled_byte_offset_refuses_the_v14sp1_table()
    {
        var db = Fixture("compiled-udt-db.xml");
        var speed = Members(db).Single(e => (string?)e.Attribute("Name") == "Speed");
        speed.Descendants().Single(e => (string?)e.Attribute("Name") == "Offset").Value = "5";
        var error = Assert.Throws<ArgumentException>(() => Build(db, Fixture("compiled-udt-declaration.xml")));
        Assert.Contains("\"MCP_RC_DB\".Motor.Speed", error.Message);
        Assert.Contains("Offset 5", error.Message); Assert.Contains("byte 4", error.Message);
        Assert.Null(data["layout"]);
    }

    [Theory]
    [InlineData("LInt")]
    [InlineData("ULInt")]
    [InlineData("LWord")]
    [InlineData("LReal")]
    [InlineData("LTime")]
    [InlineData("LTime_Of_Day")]
    [InlineData("LTOD")]
    [InlineData("LDT")]
    [InlineData("LDate_And_Time")]
    [InlineData("DT")]
    [InlineData("Date_And_Time")]
    public void Eight_byte_types_refuse_until_alignment_is_confirmed(string type)
    {
        Assert.Throws<ArgumentException>(() => Build(OneMember(type)));
        Assert.Equal("\"DB_Layout\".Value", (string?)data["unsupportedType"]?["member"]);
        Assert.Equal(type, (string?)data["unsupportedType"]?["dataType"]);
        Assert.Contains("alignment", (string?)data["unsupportedType"]?["reason"]);
    }

    [Theory]
    [InlineData("String[0]", "1..254")]
    [InlineData("String[255]", "1..254")]
    [InlineData("String[-1]", "1..254")]
    [InlineData("WString[0]", "1..16382")]
    [InlineData("WString[16383]", "1..16382")]
    [InlineData("Array[1..2] of WString[2147483648]", "1..16382")]
    public void Invalid_string_capacity_names_the_supported_range(string type, string range)
    {
        Assert.Throws<ArgumentException>(() => Build(OneMember(type)));
        Assert.Contains(range, (string?)data["unsupportedType"]?["reason"]);
    }

    [Theory]
    [InlineData("String[1]", 3)]
    [InlineData("String[2]", 4)]
    [InlineData("String[254]", 256)]
    [InlineData("WString[1]", 6)]
    [InlineData("WString[16382]", 32768)]
    public void Legal_string_capacities_use_byte_ranges(string type, int bytes)
        => Assert.Equal("P#DB10.DBX0.0 BYTE " + bytes, Assert.Single(Build(OneMember(type)).Rows)[1]);

    [Theory]
    [InlineData("SW.Blocks.FB")]
    [InlineData("SW.Blocks.FC")]
    [InlineData("SW.Blocks.GlobalDB")]
    public void Quoted_block_export_identifies_the_non_udt_kind(string kind)
    {
        var block = Fixture("udt-motortype.xml");
        block.Root!.Element("SW.Types.PlcStruct")!.Name = kind;
        Assert.Throws<ArgumentException>(() => Build(OneMember("\"MotorType\""), block));
        Assert.Contains(kind, (string?)data["unsupportedType"]?["reason"]);
        Assert.Empty(data["notRead"]!.AsArray());
    }

    [Theory]
    [InlineData("Struct")]
    [InlineData("\"MotorType\"")]
    public void Array_of_records_reads_indexed_start_values_from_each_leaf(string type)
    {
        var db = OneMember("Array[-1..1] of " + type);
        var field = Members(db).Single();
        var ns = field.Name.Namespace;
        XElement At(int i, int value) => new XElement(ns + "Subelement", new XAttribute("Path", i), new XElement(ns + "StartValue", value));
        var leaf = new XElement(ns + "Member", new XAttribute("Name", "Speed"), new XAttribute("Datatype", "Int"), At(-1, 7), At(1, 9));
        field.Add(leaf);
        var udt = Fixture("udt-motortype.xml");
        Members(udt).Single(e => (string?)e.Attribute("Name") == "Speed").Add(At(0, 3));
        var rows = Build(db, udt).Rows.Where(r => r[0].EndsWith(".Speed", StringComparison.Ordinal));
        Assert.Equal(new[] { "7", type == "Struct" ? "" : "3", "9" }, rows.Select(r => r[6]));
    }

    [Fact]
    public void Real_v21_db_with_udt_and_dtl_is_laid_out()
    {
        var rows = Build(Fixture("db-v21.xml"), Fixture("udt-motortype.xml")).Rows;
        Assert.Equal(17, rows.Count);
        Assert.Equal(new[] { "P#DB200.DBX24.0 BYTE 12", "24", "", "96", "DTL" }, rows[^1].Skip(1).Take(5));
        var sample = rows.Single(r => r[0] == "\"DB_HMI_Interface\".Samples[0]");
        Assert.Equal("DB200.DBW10", sample[1]); Assert.Equal("3", sample[6]);
        Assert.Equal("", rows.Single(r => r[0].EndsWith(".Samples[1]", StringComparison.Ordinal))[6]);
    }

    [Theory]
    [InlineData("Standard", "SW.Blocks.InstanceDB", "global DB")]
    [InlineData("Optimized", "SW.Blocks.GlobalDB", "only standard-access")]
    [InlineData("", "SW.Blocks.GlobalDB", "only standard-access")]
    public void Optimized_db_is_refused(string layout, string kind, string reason)
    {
        var db = Fixture("db-layout-optimized.xml");
        db.Descendants("SW.Blocks.GlobalDB").Single().Name = kind;
        if (layout == "") db.Descendants("MemoryLayout").Remove();
        else db.Descendants("MemoryLayout").Single().Value = layout;
        Assert.Contains(reason, Assert.Throws<ArgumentException>(() => Build(db)).Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Missing_udt_is_reported_in_notRead_and_refused()
    {
        var db = Fixture("db-layout-missing-udt.xml");
        var drive = Members(db).Single();
        drive.AddAfterSelf(new XElement(drive.Name, new XAttribute("Name", "Other"), new XAttribute("Datatype", "\"OtherType\"")));
        Assert.Throws<ArgumentException>(() => Build(db));
        Assert.Equal(new[] { "MissingDrive", "OtherType" }, data["notRead"]!.AsArray().Select(n => (string?)n!["name"]));
        Assert.All(data["notRead"]!.AsArray(), n => Assert.False(string.IsNullOrWhiteSpace((string?)n!["reason"])));
    }

    [Theory]
    [InlineData("Variant")]
    [InlineData("String[5]")]
    [InlineData("Array[Lo..2] of Int")]
    [InlineData("Array[0..1] of String[5]")]
    [InlineData("Array[0..1,0..1] of Bool")]
    [InlineData("HW_IO")]
    [InlineData("IEC_LTIMER")]
    [InlineData("DB_ANY")]
    [InlineData("Pointer")]
    public void Unsupported_types_are_refused_with_the_member(string type)
    {
        var db = type == "String[5]" ? Fixture("db-layout-odd-string.xml") : OneMember(type);
        Assert.Throws<ArgumentException>(() => Build(db));
        Assert.Equal("\"DB_Layout\".Value", (string?)data["unsupportedType"]?["member"]);
        Assert.Equal(type, (string?)data["unsupportedType"]?["dataType"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)data["unsupportedType"]?["reason"]));
    }

    [Fact]
    public void Udt_cycle_and_duplicate_names_are_refused()
    {
        var db = OneMember("\"MotorType\"");
        var udt = Fixture("udt-motortype.xml");
        Assert.Contains("duplicate", Assert.Throws<ArgumentException>(() => Build(db, udt, udt)).Message, StringComparison.OrdinalIgnoreCase);
        Members(udt)[0].SetAttributeValue("Datatype", "\"MotorType\"");
        Assert.Contains("cycle", Assert.Throws<ArgumentException>(() => Build(db, udt)).Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Symbol_paths_quote_only_when_needed_and_index_arrays()
    {
        var db = OneMember("Array[-1..0,2..3] of USInt");
        db.Descendants("Name").Single().Value = "DB name";
        Members(db)[0].SetAttributeValue("Name", "A.B");
        var rows = Build(db).Rows;
        Assert.Equal(new[] { "", "[-1,2]", "[-1,3]", "[0,2]", "[0,3]" }, rows.Select(r => r[0]["\"DB name\".\"A.B\"".Length..]));
        Assert.All(rows, r => Assert.StartsWith("\"DB name\".\"A.B\"", r[0]));
        Assert.Equal("DB10.DBB3", rows[^1][1]);
    }

    [Fact]
    public void Row_cap_refuses_more_than_10000_rows()
    {
        Assert.Equal(10000, Build(OneMember("Array[1..9999] of Byte")).Rows.Count);
        Assert.Contains("layout has more than 10000 rows; export the DB in parts",
            Assert.Throws<ArgumentException>(() => Build(OneMember("Array[1..10000] of Byte"))).Message);
    }

    [Theory]
    [InlineData("Char Byte SInt USInt", 1)]
    [InlineData("Int UInt Word Date S5Time WChar", 2)]
    [InlineData("DInt UDInt DWord Real Time Time_Of_Day", 4)]
    [InlineData("String", 256)]
    [InlineData("WString", 512)]
    public void Elementary_sizes_and_alignment(string types, int bytes)
    {
        foreach (string type in types.Split(' '))
        {
            var db = OneMember(type);
            var member = Members(db).Single();
            member.AddBeforeSelf(new XElement(member.Name, new XAttribute("Name", "Bit"), new XAttribute("Datatype", "Bool")));
            var row = Build(db).Rows[1];
            Assert.Equal(bytes == 1 ? "1" : "2", row[2]);
            Assert.Equal((8 * bytes).ToString(CultureInfo.InvariantCulture), row[4]);
        }
    }
}
