using System.Text.Json.Nodes;
using TiaMcpServer.ModelContextProtocol;
using Xunit;
using static StlSourceAnalysisTests;

[Collection(BundleSelectionCollection.Name)]
public sealed class StlSignatureCompareTests
{
    [Fact]
    public async Task Valve_rewrite_changes_only_one_signature_type()
    {
        using var host = new DiscoveryFixture("21");
        var compared = await Data(host, "ComparePlcBlockDocuments", new { leftFilePath = Fixture("FB_Valve.awl"), rightFilePath = Fixture("FB_Valve.scl") });
        var expected = JsonNode.Parse("""
            {"sections":["Input","Output","InOut","Return"],"compatible":false,"added":[],"removed":[],
             "typeChanged":[{"section":"Input","path":"Count","left":"Int","right":"DInt"}],"sectionChanged":[],"orderChanged":[]}
            """);
        Assert.True(JsonNode.DeepEquals(expected, compared["signature"]));
    }

    [Fact]
    public async Task Metrics_read_the_declared_interface_and_non_STL_comparisons_keep_their_shape()
    {
        using var host = new DiscoveryFixture("21");
        string path = Fixture("FB_Valve.awl");
        var doc = OfflineAnalysisLogic.ParseFile(path);
        Assert.Equal(("STL", "FB_Valve"), (doc.Format, doc.BlockName));
        Assert.Equal(new[] { "Open", "Close", "Count" }, doc.Members.Where(m => m.Section == "Input").Select(m => m.Path));
        var metrics = await Data(host, "ExtractPlcBlockMetrics", new { path });
        var row = Assert.Single(metrics["rows"]!.AsArray())!;
        Assert.Equal(("STL", "FB_Valve"), ((string?)row["format"], (string?)row["blockName"]));
        var members = JsonNode.Parse("""{"Input":3,"Output":2,"InOut":1,"Static":2,"Temp":3,"total":11}""");
        Assert.True(JsonNode.DeepEquals(members, row["interfaceMembers"]));
        foreach (string input in new[] { Fixture("FB_Valve.scl"), CatalogExampleFiles.BlockXml })
        {
            var result = await Data(host, "ComparePlcBlockDocuments", new { leftFilePath = input, rightFilePath = input });
            Assert.False(result.ContainsKey("signature"));
        }
        var mixed = await Data(host, "ComparePlcBlockDocuments", new { leftFilePath = Fixture("FB_Valve_mixed.awl"), rightFilePath = path });
        Assert.True((bool?)mixed["signature"]!["compatible"]);
    }

    [Fact]
    public void Signature_reports_additions_removals_moves_and_relative_order()
    {
        const string left = "FUNCTION FC5 : Bool\nVAR_INPUT\nA : Bool;\nB : Int;\nC : Int;\nD : Real;\nEND_VAR\nBEGIN\nEND_FUNCTION";
        const string right = "FUNCTION FC5 : BOOL\nVAR_INPUT\nc : INT;\nb : Int;\nNew : Real;\nEND_VAR\nVAR_OUTPUT\nA : Bool;\nEND_VAR\nBEGIN\nEND_FUNCTION";
        var result = OfflineAnalysisLogic.Compare(OfflineAnalysisLogic.ParseText(left, "left.awl"), OfflineAnalysisLogic.ParseText(right, "right.awl"), 0, 10);
        var expected = JsonNode.Parse("""
            {"sections":["Input","Output","InOut","Return"],"compatible":false,
             "added":[{"section":"Input","path":"New","datatype":"Real"}],"removed":[{"section":"Input","path":"D","datatype":"Real"}],
             "typeChanged":[],"sectionChanged":[{"path":"A","left":"Input","right":"Output"}],
             "orderChanged":[{"section":"Input","left":["B","C"],"right":["c","b"]}]}
            """);
        Assert.True(JsonNode.DeepEquals(expected, result["signature"]));
    }

    [Fact]
    public void Signature_compares_nested_members_and_quoted_segments_in_declaration_order()
    {
        const string left = """
            FUNCTION_BLOCK FB1
            VAR_INPUT
            Cfg : Struct
                MaxSpeed : Int;
                Ready : Bool;
            END_STRUCT;
            "Cfg.MaxSpeed" : Int;
            "Cmd.Run" : Bool;
            END_VAR
            BEGIN
            END_FUNCTION_BLOCK
            """;
        string right = left.Replace("MaxSpeed : Int;", "Enabled : Bool;")
            .Replace("Ready : Bool;", "Ready : Bool;\n    MaxSpeed : DInt;")
            .Replace("\"Cmd.Run\"", "\"Cmd.Start\"");
        var compared = OfflineAnalysisLogic.Compare(
            OfflineAnalysisLogic.ParseText(left, "left.awl"), OfflineAnalysisLogic.ParseText(right, "right.scl"), 0, 10);
        var expected = JsonNode.Parse("""
            {"sections":["Input","Output","InOut","Return"],"compatible":false,
             "added":[{"section":"Input","path":"Cfg.Enabled","datatype":"Bool"},{"section":"Input","path":"\"Cmd.Start\"","datatype":"Bool"}],
             "removed":[{"section":"Input","path":"\"Cmd.Run\"","datatype":"Bool"}],
             "typeChanged":[{"section":"Input","path":"Cfg.MaxSpeed","left":"Int","right":"DInt"}],"sectionChanged":[],
             "orderChanged":[{"section":"Input","left":["Cfg","Cfg.MaxSpeed","Cfg.Ready","\"Cfg.MaxSpeed\""],
                               "right":["Cfg","Cfg.Ready","Cfg.MaxSpeed","\"Cfg.MaxSpeed\""]}]}
            """);
        Assert.True(JsonNode.DeepEquals(expected, compared["signature"]), compared["signature"]!.ToJsonString());
    }

    [Fact]
    public void Xml_signature_keeps_inline_declarations_and_ignores_exported_type_details()
    {
        const string source = """
            FUNCTION_BLOCK FB1
            VAR_INPUT
            Drive : "DriveType";
            "Cfg.List" : Array[1..2] of Struct
                Ready : Bool;
            END_STRUCT;
            END_VAR
            BEGIN
            END_FUNCTION_BLOCK
            """;
        const string xml = """
            <Document><SW.Blocks.FB ID="0"><AttributeList><Name>FB1</Name><Interface>
            <Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5"><Section Name="Input">
              <Member Name="Drive" Datatype="&quot;DriveType&quot;"><Sections><Section Name="None">
                <Member Name="State" Datatype="Struct"><Member Name="Running" Datatype="Bool"/></Member>
              </Section></Sections></Member>
              <Member Name="Cfg.List" Datatype="Array[1..2] of Struct">
                <Member Name="Ready" Datatype="Bool"/>
                <Member Name="Details" Datatype="Struct" Informative="1"><Member Name="Size" Datatype="Int"/></Member>
              </Member>
              <Sections Datatype="&quot;BaseFB&quot;"><Section Name="Input"><Member Name="Inherited" Datatype="Int"/></Section></Sections>
            </Section></Sections></Interface></AttributeList></SW.Blocks.FB></Document>
            """;
        var stl = OfflineAnalysisLogic.ParseText(source, "drive.awl");
        JsonObject Compare(string export) => OfflineAnalysisLogic.Compare(stl, OfflineAnalysisLogic.ParseText(export, "drive.xml"), 0, 10);

        var equal = Compare(xml);
        Assert.True((bool?)equal["signature"]!["compatible"], equal["signature"]!.ToJsonString());
        var expanded = equal["structural"]!["interface"]!["added"]!.AsArray().Select(m => (string?)m!["path"]);
        Assert.Contains("Drive.State.Running", expanded);
        Assert.Contains("Base.Inherited", expanded);
        Assert.Contains("\"Cfg.List\".Details.Size", expanded);
        var changed = Compare(xml.Replace("Name=\"Ready\" Datatype=\"Bool\"", "Name=\"Ready\" Datatype=\"Int\""))["signature"]!;
        Assert.False((bool?)changed["compatible"]);
        Assert.Equal("\"Cfg.List\".Ready", (string?)Assert.Single(changed["typeChanged"]!.AsArray())!["path"]);
    }

    [Fact]
    public void Xml_and_stl_signatures_compare_a_leaf_inside_two_inline_structs()
    {
        const string xml = """
            <Document><SW.Blocks.FB ID="0"><AttributeList><Name>FB1</Name><Interface>
            <Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5"><Section Name="Input">
              <Member Name="Drive" Datatype="Struct">
                <Member Name="Limits" Datatype="Struct"><Member Name="MaxSpeed" Datatype="Int"/></Member>
              </Member>
            </Section></Sections></Interface></AttributeList></SW.Blocks.FB></Document>
            """;
        const string stl = """
            FUNCTION_BLOCK FB1
            VAR_INPUT
                Drive : Struct
                    Limits : Struct
                        MaxSpeed : Int;
                    END_STRUCT;
                END_STRUCT;
            END_VAR
            BEGIN
            END_FUNCTION_BLOCK
            """;
        var export = OfflineAnalysisLogic.ParseText(xml, "drive.xml");
        JsonNode Signature(string source) => OfflineAnalysisLogic.Compare(export,
            OfflineAnalysisLogic.ParseText(source, "drive.awl"), 0, 10)["signature"]!;

        Assert.True((bool?)Signature(stl)["compatible"]);
        var changed = Signature(stl.Replace("MaxSpeed : Int;", "MaxSpeed : DInt;"));
        Assert.False((bool?)changed["compatible"]);
        var member = Assert.Single(changed["typeChanged"]!.AsArray())!;
        Assert.Equal(("Input", "Drive.Limits.MaxSpeed", "Int", "DInt"),
            ((string?)member["section"], (string?)member["path"], (string?)member["left"], (string?)member["right"]));
    }

    [Fact]
    public void Data_only_AWL_document_renders_its_members_and_source()
    {
        const string source = "DATA_BLOCK DB 3\nSTRUCT\n Ready : Bool;\nEND_STRUCT;\nBEGIN\n Ready := FALSE;\nEND_DATA_BLOCK";
        var rendered = PlcDocumentationLogic.RenderText(source, "data.awl");
        Assert.Equal(("DB3", "GlobalDB", "STL"), (rendered.Document.BlockName, rendered.Document.BlockType, rendered.Document.Language));
        Assert.Empty(rendered.Networks);
        Assert.Contains("| Static | `Ready` | Bool |", rendered.Markdown);
        Assert.Contains("```text\nDATA_BLOCK DB 3", rendered.Markdown);
    }

    [Fact]
    public void Annotation_scan_uses_each_AWL_block_and_original_lines()
    {
        var source = File.ReadAllText(Fixture("Multi.awl"))
            .Replace("Ready : Bool;", "Ready : Bool; // TODO outside the selected function")
            .Replace("Read input", "TODO read input")
            .Replace("A #In1;", "A #In1; // TODO review this condition");
        var annotations = OfflineAnalysisLogic.ScanText("Multi.awl", source, new[] { "TODO" });
        Assert.Equal(new[] { ("UDT_Status", (int?)null, 3, "sourceComment"), ("FC_Old", (int?)1, 21, "networkTitle"),
            ("FC_Old", (int?)1, 22, "sourceComment") },
            annotations.Select(a => (a.BlockName, a.Network, a.Line, a.Kind)));
    }

    [Fact]
    public void Annotation_scan_numbers_explicit_networks_in_an_AWL_fragment()
    {
        const string source = """
            // TODO file header
            NETWORK
            A #Enable; // TODO first network

            // FIXME still in first network
            END_NETWORK
            // TODO between networks
            NETWORK
            // TODO second network
            = #Ready;
            END_NETWORK
            // FIXME after networks
            """;
        var rows = OfflineAnalysisLogic.ScanText("fragment.awl", source, new[] { "TODO", "FIXME" });
        Assert.Equal(new[] { ("", (int?)null, 1), ("", (int?)1, 3), ("", (int?)1, 5),
            ("", null, 7), ("", (int?)2, 9), ("", null, 12) }, rows.Select(a => (a.BlockName, a.Network, a.Line)));
    }

    [Fact]
    public void Annotation_scan_resets_networks_and_leaves_rows_between_blocks_unattributed()
    {
        const string source = """
            // TODO header
            FUNCTION FC 1 : Void
            BEGIN
            NETWORK
            A #In;
            NETWORK
            TITLE = FIXME condition
            END_FUNCTION // TODO end
            // TODO between
            FUNCTION FC 2 : Void // FIXME declaration
            BEGIN
            NETWORK
            A #In; // TODO condition
            END_FUNCTION
            // FIXME trailer
            """;
        var rows = OfflineAnalysisLogic.ScanText("two.awl", source, new[] { "TODO", "FIXME" });
        Assert.Equal(new[] { ("", (int?)null, 1), ("FC1", (int?)2, 7), ("FC1", null, 8), ("", null, 9),
            ("FC2", null, 10), ("FC2", (int?)1, 13), ("", null, 15) }, rows.Select(a => (a.BlockName, a.Network, a.Line)));
    }

    [Fact]
    public void Multi_block_selection_preserves_return_and_absolute_file_lines()
    {
        var doc = OfflineAnalysisLogic.ParseFile(Fixture("Multi.awl"));
        Assert.Equal("STL", doc.Format);
        Assert.Equal("FC_Old", doc.BlockName);
        Assert.Contains("Source contains 3 blocks; only FC_Old was read.", doc.Warnings);
        var result = Assert.Single(doc.Members, m => m.Section == "Return");
        Assert.Equal(("Ret_Val", "Void"), (result.Path, result.Datatype));
        var network = Assert.Single(doc.Networks);
        Assert.Equal("STL", network.Language);
        Assert.Equal(new[] { 22, 23, 24 }, network.FileLineNumbers);
        Assert.DoesNotContain("END_FUNCTION", network.SourceLines);
    }
}
