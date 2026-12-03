extern alias toolpipeline;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.Exchange;
using TiaMcpServer.ModelContextProtocol;
using Xunit;
using Host = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer;

public sealed class ConvertEngineeringTableToolTests
{
    public static IEnumerable<object[]> Releases() => CanonicalParameterRound2Tests.Releases();

    [Theory, MemberData(nameof(Releases))]
    public async Task Discovery_and_usage_expose_the_table_contract_on_every_release(string release)
    {
        using var worker = new HardwareAddressingAdmissionTests.UnboundWorker();
        IReadOnlyList<McpServerTool>? published = null;
        var registry = LegacyHostToolRegistry.Create(worker, release, false, usageRoster: () => published!, hostPorts: false);
        using var pipeline = new toolpipeline::TiaMcp.FoundationHost.EngineHostPipeline(release, worker, registry);
        published = pipeline.AllTools;
        using var session = pipeline.EnterSession();
        async Task<CallToolResult> Call(string name, object args) => await published.Single(t => t.ProtocolTool.Name == name).InvokeAsync(
            new RequestContext<CallToolRequestParams>(DispatchProxy.Create<IMcpServer, VersionControlAdmissionTests.ServerProxy>()) {
                Params = new() { Name = name, Arguments = JsonSerializer.SerializeToElement(args).Deserialize<Dictionary<string, JsonElement>>() } });
        var found = Body(await Call("FindTools", new { query = "ConvertEngineeringTable", limit = 1 }));
        Assert.True((bool?)found["ok"], found.ToJsonString()); Assert.Contains("ConvertEngineeringTable", found.ToJsonString());
        var descriptor = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.AllToolDescriptors()["ConvertEngineeringTable"];
        Assert.Contains("64-bit scalar types", descriptor.Tool.Description); Assert.Contains("malformed XML", descriptor.Tool.Description);
        var described = TiaOpenness.Shared.ToolUsageCatalog.Describe("ConvertEngineeringTable", release, "full-engine", descriptor.Tool.Description!,
            JsonNode.Parse(descriptor.Tool.InputSchema.GetRawText())!.AsObject(), operation: "fromTable");
        Assert.Equal("fromTable", (string?)described["example"]?["request"]?["params"]?["arguments"]?["direction"]);
        var usage = Body(await Call("GetToolUsage", new { toolName = "ConvertEngineeringTable", operation = "fromTable" }));
        Assert.True((bool?)usage["ok"], usage.ToJsonString());
        Assert.Equal("fromTable", (string?)usage["data"]?["example"]?["request"]?["params"]?["arguments"]?["direction"]);
        Assert.Contains("10000", usage.ToJsonString()); Assert.Contains("SystemConstant", usage.ToJsonString());
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Registered_file_tool_previews_then_writes_exact_target_and_refuses_overwrite(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        Assert.Contains("ConvertEngineeringTable", PortedFamilies.ToolReleases.Where(p => p.Value.Contains(release)).Select(p => p.Key));
        Assert.Equal("FILE", ToolMetadata.Find("ConvertEngineeringTable")!.Operation);
        string file = Path.Combine(fixture.Root, "rows.xlsx");
        var args = new JsonObject { ["kind"] = "rows", ["direction"] = "toTable", ["exportFile"] = file,
            ["rows"] = new JsonArray(new JsonObject { ["Name"] = "电机/1", ["Address"] = "%M0.0", ["Value"] = "0010",
                ["Enabled"] = true, ["Number"] = -1 }) };
        var preview = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)preview["ok"], preview.ToJsonString()); Assert.False(File.Exists(file));
        Assert.True((bool?)preview["data"]?["dryRun"]); Assert.Equal(file, (string?)preview["data"]?["exportFile"]);
        args["dryRun"] = false;
        var executed = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)executed["ok"], executed.ToJsonString());
        Assert.Equal(new[] { file }, Directory.GetFiles(fixture.Root));
        Assert.Equal(file, (string?)executed["data"]?["output"]?["path"]);
        Assert.Equal(new FileInfo(file).Length, (long)executed["data"]!["output"]!["bytes"]!);
        Assert.Equal(64, ((string)executed["data"]!["output"]!["sha256"]!).Length);
        byte[] before = File.ReadAllBytes(file);
        var refused = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.False((bool?)refused["ok"]); Assert.Equal(before, File.ReadAllBytes(file));
        var read = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "fromTable", inputPath = file }));
        Assert.True((bool?)read["ok"], read.ToJsonString());
        Assert.Equal("电机/1", (string?)read["data"]?["rows"]?[0]?["Name"]);
        Assert.Equal("0010", (string?)read["data"]?["rows"]?[0]?["Value"]);
        Assert.Equal("true", (string?)read["data"]?["rows"]?[0]?["Enabled"]);
        Assert.Equal("-1", (string?)read["data"]?["rows"]?[0]?["Number"]);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Rows_from_table_pages_fifty_without_an_output_file(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        string file = Path.Combine(fixture.Root, "input.csv");
        File.WriteAllBytes(file, TableFile.WriteCsv(new TableData(new[] { "Name" }, Enumerable.Range(0, 51).Select(i => new[] { i.ToString() }))));
        var first = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "fromTable", inputPath = file }));
        Assert.True((bool?)first["ok"], first.ToJsonString());
        Assert.Equal(50, first["data"]!["rows"]!.AsArray().Count); Assert.Equal(51, (int)first["data"]!["total"]!);
        Assert.Equal(50, (int)first["meta"]!["paging"]!["nextOffset"]!);
        var last = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "fromTable", inputPath = file,
            offset = 50, dryRun = false }));
        Assert.True((bool?)last["ok"], last.ToJsonString()); Assert.Single(last["data"]!["rows"]!.AsArray());
        Assert.True((bool?)last["meta"]?["paging"]?["complete"]); Assert.Null(last["data"]?["exportFile"]);
        Assert.Equal(new[] { file }, Directory.GetFiles(fixture.Root));
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Default_target_uses_session_directory_and_correct_extension(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var preview = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable", format = "csv",
            rows = new[] { new { Name = "x" } } }));
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        string path = (string)preview["data"]!["exportFile"]!;
        Assert.Equal("ConvertEngineeringTable.Rows.csv", Path.GetFileName(path));
        Assert.EndsWith(".csv", path);
        Assert.StartsWith(TiaOpenness.Shared.DataLocations.Current.OutputRoot, path);
        Assert.False(File.Exists(path));
        var second = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable", format = "csv",
            rows = new[] { new { Name = "x" } } }));
        Assert.True((bool?)second["ok"], second.ToJsonString());
        Assert.Equal(path, (string?)second["data"]?["exportFile"]);
        var executed = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable", format = "csv",
            rows = new[] { new { Name = "x" } }, dryRun = false }));
        Assert.True((bool?)executed["ok"], executed.ToJsonString());
        Assert.Equal(path, (string?)executed["data"]?["exportFile"]); Assert.True(File.Exists(path));
        Assert.Equal(path, (string?)executed["data"]?["output"]?["path"]);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Default_table_outputs_include_encoded_names_and_refuse_existing_targets(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int i = 0;
        foreach (string name in new[] { "表/一", "表/二", "表/一" })
        {
            string source = Path.Combine(fixture.Root, "source" + i++ + ".xml");
            File.WriteAllText(source, "<Document><Engineering version=\"V21\"/><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>"
                + name + "</Name></AttributeList><ObjectList/></SW.Tags.PlcTagTable></Document>");
            var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "plcTagTable", direction = "toTable", inputPath = source,
                format = "csv", dryRun = false }));
            if (i == 3)
            {
                Assert.False((bool?)result["ok"]); Assert.Contains("exportFile", (string?)result["error"]?["message"]);
                continue;
            }
            Assert.True((bool?)result["ok"], result.ToJsonString());
            string path = (string)result["data"]!["exportFile"]!;
            Assert.Equal("ConvertEngineeringTable." + ObjectFileNameEncoding.Encode(name) + ".csv", Path.GetFileName(path));
            Assert.True(outputs.Add(path)); Assert.True(File.Exists(path));
        }
        Assert.Equal(2, outputs.Count);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Default_merge_output_and_next_step_are_identical_in_preview_and_execution(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var session = fixture.EnterSession();
        string template = Path.Combine(fixture.Root, "template.xml"), input = Path.Combine(fixture.Root, "input.csv");
        string source = Path.Combine(TiaMcp.Engine.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
            "tests", "FoundationHost", "TiaMcp.ToolPipeline.Tests", "Fixtures", "TableExchange", "tags-v21.xml");
        File.Copy(source, template);
        var document = PlcTagTableExchange.Parse(File.ReadAllText(template));
        File.WriteAllBytes(input, TableFile.WriteCsv(PlcTagTableExchange.ToTable(document)));
        var args = new JsonObject { ["kind"] = "plcTagTable", ["direction"] = "fromTable", ["inputPath"] = input, ["templatePath"] = template };
        var preview = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        string path = (string)preview["data"]!["exportFile"]!;
        Assert.Equal("ConvertEngineeringTable." + ObjectFileNameEncoding.Encode(PlcTagTableExchange.Name(document)) + ".xml", Path.GetFileName(path));
        Assert.Equal(path, (string?)preview["data"]?["nextStep"]?["arguments"]?["importPath"]); Assert.False(File.Exists(path));
        args["dryRun"] = false;
        var executed = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)executed["ok"], executed.ToJsonString());
        Assert.Equal(path, (string?)executed["data"]?["exportFile"]);
        Assert.Equal(path, (string?)executed["data"]?["output"]?["path"]);
        Assert.Equal(path, (string?)executed["data"]?["nextStep"]?["arguments"]?["importPath"]);
        byte[] bytes = File.ReadAllBytes(path);
        var conflict = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.False((bool?)conflict["ok"]); Assert.Contains("exportFile", (string?)conflict["error"]?["message"]);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("csv")]
    [InlineData("xlsx")]
    public async Task Rows_roundtrip_preserves_an_empty_row_before_data(string format)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string output = Path.Combine(fixture.Root, "null-row." + format);
        var written = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable", format, exportFile = output,
            rows = new object[] { new { A = (int?)null }, new { A = (int?)1 } }, dryRun = false }));
        Assert.True((bool?)written["ok"], written.ToJsonString());
        var read = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "fromTable", inputPath = output }));
        Assert.True((bool?)read["ok"], read.ToJsonString()); Assert.Equal(2, (int?)read["data"]?["total"]);
        Assert.Equal("", (string?)read["data"]?["rows"]?[0]?["A"]); Assert.Equal("1", (string?)read["data"]?["rows"]?[1]?["A"]);
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Outside_output_root_is_denied_before_conversion_writes(string release)
    {
        string settingsPath = TiaOpenness.Shared.ApprovalSettings.SettingsPath;
        byte[]? settings = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        var previous = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests;
        int cards = 0;
        toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests = (card, _, _) => {
            cards++; Assert.Equal("ConvertEngineeringTable", card.Tool);
            return Task.FromResult(new TiaOpenness.Shared.ApprovalOutcome(card, false, "denied"));
        };
        try
        {
            new TiaOpenness.Shared.ApprovalSettings(true, 1).Save(settingsPath);
            using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
            string target = Path.Combine(Path.GetDirectoryName(TiaOpenness.Shared.DataLocations.Current.OutputRoot)!,
                "outside-conversion-" + Guid.NewGuid().ToString("N") + ".csv");
            var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable", format = "csv",
                rows = new[] { new { Name = "x" } }, exportFile = target, dryRun = false }));
            Assert.Equal("CONFIRMATION_REQUIRED", (string?)result["error"]?["code"]);
            Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
            Assert.Equal(1, cards); Assert.False(File.Exists(target));
        }
        finally
        {
            toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests = previous;
            if (settings == null) File.Delete(settingsPath); else File.WriteAllBytes(settingsPath, settings);
        }
    }

    [Theory]
    [InlineData("csv", "bad.xlsx")]
    [InlineData("xlsx", "bad.csv")]
    public async Task Wrong_extension_is_refused_before_writing(string format, string name)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable", format,
            rows = new[] { new { Name = "x" } }, exportFile = Path.Combine(fixture.Root, name), dryRun = false }));
        Assert.False((bool?)result["ok"]); Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Empty(Directory.GetFiles(fixture.Root));
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Plc_tag_table_conversion_previews_merge_and_preserves_template(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        string xml = Path.Combine(fixture.Root, "source.xml"), csv = Path.Combine(fixture.Root, "edit.csv"), output = Path.Combine(fixture.Root, "out.xml");
        File.WriteAllText(xml, "<Document><Engineering version=\"V21\"/><DocumentInfo/><SW.Tags.PlcTagTable ID=\"0\">"
            + "<AttributeList><Name>Tags</Name></AttributeList><ObjectList><SW.Tags.PlcTag ID=\"1\" CompositionName=\"Tags\">"
            + "<AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>%M0.0</LogicalAddress><Name>Run</Name></AttributeList>"
            + "</SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>", new UTF8Encoding(false));
        var toTable = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "plcTagTable", direction = "toTable", inputPath = xml,
            format = "csv", exportFile = csv, dryRun = false }));
        Assert.True((bool?)toTable["ok"], toTable.ToJsonString());
        var table = TableFile.ReadCsv(File.ReadAllBytes(csv)); table.Rows[0][3] = "%M1.0"; File.WriteAllBytes(csv, TableFile.WriteCsv(table));
        var args = new JsonObject { ["kind"] = "plcTagTable", ["direction"] = "fromTable", ["inputPath"] = csv,
            ["templatePath"] = xml, ["exportFile"] = output };
        var preview = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)preview["ok"], preview.ToJsonString()); Assert.False(File.Exists(output));
        Assert.Equal(1, (int)preview["data"]!["changes"]!["updated"]!);
        Assert.Equal("ImportPlcTagTable", (string?)preview["data"]?["nextStep"]?["tool"]);
        args["dryRun"] = false;
        var applied = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)applied["ok"], applied.ToJsonString()); Assert.Contains("%M1.0", File.ReadAllText(output));
        Assert.Contains("%M0.0", File.ReadAllText(xml));
    }

    [Fact]
    public async Task Missing_output_parent_preserves_column_names_and_identifies_export_file()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "rows", direction = "toTable",
            rows = new[] { new { Name = "One", Address = "%M1.0" } }, format = "csv",
            exportFile = Path.Combine(fixture.Root, "missing", "rows.csv"), dryRun = false }));
        Assert.Equal("PRECONDITION_FAILED", (string?)result["error"]?["code"]);
        Assert.Equal("output-parent-missing", (string?)result["error"]?["details"]?["condition"]);
        Assert.Equal("exportFile", (string?)result["error"]?["details"]?["parameter"]);
        Assert.Contains("parent directory", (string?)result["error"]?["message"]);
        Assert.Equal(new[] { "Name", "Address" }, result["data"]!["columns"]!.AsArray().Select(c => (string)c!));
    }

    private static string LayoutFixture(string name) => Path.Combine(CatalogExampleFiles.Repository,
        "tests/FoundationHost/TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange", name);

    [Theory]
    [InlineData("xlsx")]
    [InlineData("csv")]
    public async Task Data_block_layout_previews_then_writes_xlsx_and_csv(string format)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string output = Path.Combine(fixture.Root, "layout." + format);
        var args = new JsonObject { ["kind"] = "dataBlockLayout", ["direction"] = "toTable", ["inputPath"] = LayoutFixture("db-layout.xml"),
            ["templatePath"] = LayoutFixture("udt-motortype.xml"), ["format"] = format, ["exportFile"] = output };
        var preview = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)preview["ok"], preview.ToJsonString()); Assert.False(File.Exists(output));
        var columns = new[] { "SymbolPath", "S7Address", "ByteOffset", "BitOffset", "SizeBits", "DataType", "StartValue", "Comment" };
        Assert.Equal(columns, preview["data"]!["columns"]!.AsArray().Select(c => (string?)c));
        Assert.Equal(39, (int?)preview["data"]?["rowCount"]); Assert.Equal("DB10.DBX0.0", (string?)preview["data"]?["rows"]?[0]?["S7Address"]);
        args["dryRun"] = false;
        var result = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.Equal(output, (string?)result["data"]?["output"]?["path"]);
        var bytes = File.ReadAllBytes(output);
        var table = format == "csv" ? TableFile.ReadCsv(bytes) : TableFile.ReadXlsx(bytes, "DataBlockLayout");
        Assert.Equal(39, table.Rows.Count); Assert.Equal(columns, table.Columns); Assert.Equal("DB10.DBX94.0", table.Rows[^1][1]);
        if (format == "xlsx")
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(output);
            using var workbook = archive.GetEntry("xl/workbook.xml")!.Open();
            var sheet = System.Xml.Linq.XDocument.Load(workbook).Descendants().Single(e => e.Name.LocalName == "sheet");
            Assert.Equal("DataBlockLayout", (string?)sheet.Attribute("name"));
        }
        Assert.False((bool?)Body(await fixture.Call("ConvertEngineeringTable", args))["ok"]); Assert.Equal(bytes, File.ReadAllBytes(output));
    }

    [Fact]
    public void Applying_a_reviewed_layout_hash_after_a_udt_edit_refuses_before_execution()
    {
        using var files = new VersionControlAdmissionTests.FileToolFixture("21");
        string db = Path.Combine(files.Root, "db.xml"), udt = Path.Combine(files.Root, "motor.xml");
        File.Copy(LayoutFixture("db-layout.xml"), db); File.Copy(LayoutFixture("udt-motortype.xml"), udt);
        using var worker = new WritePreviewCoverageTests.PlanWorker();
        using var pipeline = new toolpipeline::TiaMcp.FoundationHost.EngineHostPipeline("21", worker, Array.Empty<McpServerTool>());
        using var session = pipeline.EnterSession();
        const string tool = "ConvertEngineeringTable";
        var args = new { kind = "dataBlockLayout", direction = "toTable", inputPath = db, format = "csv",
            exportFile = Path.Combine(files.Root, "db.csv") };
        CallToolResult Execute() => throw new InvalidOperationException("A stale layout must not execute.");
        var preview = Body(Host.RunWritePreview(tool, true, args, Execute));
        Assert.True((bool?)preview["ok"], preview.ToJsonString());
        string hash = (string)preview["data"]!["planHash"]!;
        File.AppendAllText(udt, "<!-- revised export -->");
        var result = Body(Host.RunWritePreview(tool, false, args, Execute, hash, "C:/Projects/original.ap21"));
        Assert.Equal("PLAN_STALE", (string?)result["error"]?["code"]);
        Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
        Assert.False(File.Exists(args.exportFile));
    }

    [Theory]
    [InlineData("motor.XML", true)]
    [InlineData("notes.txt", false)]
    public async Task Layout_approval_binds_only_xml_in_the_default_search_root(string changedFile, bool stale)
    {
        string target = Path.Combine(Path.GetDirectoryName(TiaOpenness.Shared.DataLocations.Current.OutputRoot)!,
            "reviewed-layout-" + Guid.NewGuid().ToString("N") + ".csv");
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string nested = Directory.CreateDirectory(Path.Combine(fixture.Root, "nested")).FullName;
        string db = Path.Combine(fixture.Root, "db.xml");
        File.Copy(LayoutFixture("db-layout.xml"), db);
        File.Copy(LayoutFixture("udt-motortype.xml"), Path.Combine(nested, "motor.XML"));
        var previous = toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests;
        string settingsPath = TiaOpenness.Shared.ApprovalSettings.SettingsPath;
        byte[]? saved = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        int approvals = 0;
        string? reviewedHash = null;
        try
        {
            new TiaOpenness.Shared.ApprovalSettings(true, 1).Save(settingsPath);
            var args = new JsonObject { ["kind"] = "dataBlockLayout", ["direction"] = "toTable", ["inputPath"] = db,
                ["format"] = "csv", ["exportFile"] = target };
            var preview = Body(await fixture.Call("ConvertEngineeringTable", args));
            Assert.True((bool?)preview["ok"], preview.ToJsonString());
            toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests = (card, settings, _) => {
                Assert.True(settings.Enabled);
                reviewedHash = card.PlanHash;
                approvals++;
                File.AppendAllText(Path.Combine(nested, changedFile), "<!-- changed after preview -->");
                return Task.FromResult(new TiaOpenness.Shared.ApprovalOutcome(card, false, null, delegated: true));
            };
            args["dryRun"] = false;
            var result = Body(await fixture.Call("ConvertEngineeringTable", args));
            Assert.Equal(1, approvals);
            if (stale)
            {
                Assert.Equal("PLAN_STALE", (string?)result["error"]?["code"]);
                Assert.Equal(reviewedHash, (string?)result["error"]?["details"]?["planHash"]);
                Assert.Equal("not-started", (string?)result["meta"]?["execution"]);
            }
            else Assert.True((bool?)result["ok"], result.ToJsonString());
            Assert.Equal(!stale, File.Exists(target));
        }
        finally
        {
            toolpipeline::TiaMcpServer.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests = previous;
            if (saved == null) File.Delete(settingsPath); else File.WriteAllBytes(settingsPath, saved);
            File.Delete(target);
        }
    }

    [Fact]
    public async Task Compiled_db_offset_mismatch_reports_the_member_and_writes_nothing()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("14sp1");
        var db = System.Xml.Linq.XDocument.Load(LayoutFixture("compiled-udt-db.xml"));
        var speed = db.Descendants().Single(e => e.Name.LocalName == "Member" && (string?)e.Attribute("Name") == "Speed");
        speed.Descendants().Single(e => (string?)e.Attribute("Name") == "Offset").Value = "5";
        string input = Path.Combine(fixture.Root, "compiled.xml"), output = Path.Combine(fixture.Root, "layout.csv");
        db.Save(input);
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "toTable", inputPath = input,
            templatePath = LayoutFixture("compiled-udt-declaration.xml"), exportFile = output, format = "csv", dryRun = false }));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains("\"MCP_RC_DB\".Motor.Speed", (string?)result["data"]?["reason"]);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task One_malformed_xml_refuses_the_layout_even_when_no_udt_is_referenced()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string input = Path.Combine(fixture.Root, "db.xml"), output = Path.Combine(fixture.Root, "layout.csv");
        File.WriteAllText(input, File.ReadAllText(LayoutFixture("db-layout-variant.xml")).Replace("Variant", "Int"));
        File.WriteAllText(Path.Combine(fixture.Root, "other.xml"), "<Document>");
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "toTable",
            inputPath = input, exportFile = output, format = "csv", dryRun = false }));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Data_block_layout_refuses_fromTable()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "fromTable" }));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Equal("/direction", (string?)result["error"]?["details"]?["parameter"]);
        Assert.Contains("toTable", (string?)result["data"]?["reason"]);
    }

    [Fact]
    public async Task Data_block_layout_default_name_uses_the_db_name()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        using var session = fixture.EnterSession();
        string input = Path.Combine(fixture.Root, "input.xml");
        File.WriteAllText(input, File.ReadAllText(LayoutFixture("db-layout.xml")).Replace("DB_Layout", "DB/Line"));
        File.Copy(LayoutFixture("udt-motortype.xml"), Path.Combine(fixture.Root, "motor.xml"));
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "toTable", inputPath = input }));
        Assert.True((bool?)result["ok"], result.ToJsonString());
        string output = (string)result["data"]!["exportFile"]!;
        Assert.Equal("ConvertEngineeringTable." + ObjectFileNameEncoding.Encode("DB/Line") + ".Layout.xlsx", Path.GetFileName(output));
        Assert.False(File.Exists(output));
    }

    [Theory, MemberData(nameof(Releases))]
    public async Task Layout_example_is_selectable_and_runs_on_each_release(string release)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture(release);
        using var discovery = new DiscoveryFixture(release);
        var usage = await discovery.Call("GetToolUsage", new { toolName = "ConvertEngineeringTable", operation = "dbLayoutToTable" });
        Assert.True((bool?)usage["ok"], usage.ToJsonString());
        var args = usage["data"]!["example"]!["request"]!["params"]!["arguments"]!.DeepClone().AsObject();
        Assert.Equal("dataBlockLayout", (string?)args["kind"]); Assert.Equal("toTable", (string?)args["direction"]);
        new CatalogExampleFiles(release, fixture.Root, "").Bind("ConvertEngineeringTable", args, fixture.Root);
        var result = Body(await fixture.Call("ConvertEngineeringTable", args));
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.Equal("DB_HMI_Interface", (string?)result["data"]?["layout"]?["dbName"]);
    }

    [Fact]
    public async Task Data_block_layout_finds_udts_in_a_templatePath_directory()
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        string directory = Directory.CreateDirectory(Path.Combine(fixture.Root, "types")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(directory, "sub")).FullName;
        File.Copy(LayoutFixture("udt-motortype.xml"), Path.Combine(nested, "arbitrary.XML"));
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "toTable",
            inputPath = LayoutFixture("db-v21.xml"), templatePath = directory, exportFile = Path.Combine(fixture.Root, "db.xlsx") }));
        Assert.True((bool?)result["ok"], result.ToJsonString());
        Assert.Equal("MotorType", (string?)Assert.Single(result["data"]!["layout"]!["udtsUsed"]!.AsArray()));
        Assert.Empty(result["data"]!["notRead"]!.AsArray());
    }

    [Theory]
    [InlineData("db-layout-missing-udt.xml", "notRead")]
    [InlineData("db-layout-variant.xml", "unsupportedType")]
    [InlineData("db-layout-optimized.xml", "reason")]
    public async Task Data_block_layout_refusals_preserve_evidence_and_write_nothing(string name, string evidence)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "toTable",
            inputPath = LayoutFixture(name), templatePath = fixture.Root, dryRun = false, exportFile = Path.Combine(fixture.Root, "db.xlsx") }));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.NotNull(result["data"]?[evidence]); Assert.False(string.IsNullOrWhiteSpace((string?)result["data"]?["reason"]));
        Assert.Empty(Directory.GetFiles(fixture.Root));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Data_block_layout_reports_a_bounded_udt_search(bool byteLimit)
    {
        using var fixture = new VersionControlAdmissionTests.FileToolFixture("21");
        if (byteLimit)
        {
            using var file = File.Create(Path.Combine(fixture.Root, "large.xml"));
            file.SetLength(64 * 1024 * 1024 + 1);
        }
        else
            for (int i = 0; i < 2001; i++) File.WriteAllText(Path.Combine(fixture.Root, i + ".xml"), "<Document/>");
        var result = Body(await fixture.Call("ConvertEngineeringTable", new { kind = "dataBlockLayout", direction = "toTable",
            inputPath = LayoutFixture("db-layout.xml"), templatePath = fixture.Root, exportFile = Path.Combine(fixture.Root, "db.xlsx") }));
        Assert.Equal("INVALID_ARGUMENT", (string?)result["error"]?["code"]);
        Assert.Contains(result["data"]!["notRead"]!.AsArray(), item => (string?)item!["reason"] == "search limit");
        var inputs = new JsonObject { ["kind"] = "dataBlockLayout", ["direction"] = "toTable",
            ["inputPath"] = LayoutFixture("db-layout.xml"), ["templatePath"] = fixture.Root };
        var refused = Assert.Throws<AdapterPreconditionException>(() => TiaMcp.Logic.V4.CallerInputFiles.Snapshot("ConvertEngineeringTable", inputs));
        Assert.Contains("search limit", refused.Message);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "db.xlsx")));
    }

    private static JsonObject Body(ModelContextProtocol.Protocol.CallToolResult result) => result.StructuredContent!.AsObject();
}
