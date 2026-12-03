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
            Row($"Arr[{i}]", start, "", 32, $"DB10.DBD{start}");
            Row($"Arr[{i}].Flag", start, "0", 1, $"DB10.DBX{start}.0");
            Row($"Arr[{i}].Val", start + 2, "", 16, $"DB10.DBW{start + 2}");
        }
        Row("Bits", 48, "", 16, "DB10.DBW48");
        for (int i = 0; i < 10; i++)
            Row($"Bits[{i}]", 48 + i / 8, (i % 8).ToString(CultureInfo.InvariantCulture), 1, $"DB10.DBX{48 + i / 8}.{i % 8}");
        Row("M", 50, "", 32, "DB10.DBD50"); Row("M.Run", 50, "0", 1, "DB10.DBX50.0"); Row("M.Speed", 52, "", 16, "DB10.DBW52");
        Row("T", 54, "", 96, "P#DB10.DBX54.0 BYTE 12"); Row("W", 66, "", 192, "P#DB10.DBX66.0 BYTE 24");
        Row("L", 90, "", 64, "P#DB10.DBX90.0 BYTE 8"); Row("Tail", 98, "0", 1, "DB10.DBX98.0");
        Assert.Equal(39, rows.Count);
        Assert.Equal("true", table.Rows[0][6]); Assert.Equal("First bit", table.Rows[0][7]);
        Assert.Equal("en-US", (string?)data["commentCulture"]);
        Assert.Equal(100, (int?)data["layout"]?["sizeBytes"]); Assert.Equal(10, (int?)data["layout"]?["dbNumber"]);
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
    [InlineData("LInt ULInt LWord LReal LTime LTime_Of_Day LDT Date_And_Time", 8)]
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
