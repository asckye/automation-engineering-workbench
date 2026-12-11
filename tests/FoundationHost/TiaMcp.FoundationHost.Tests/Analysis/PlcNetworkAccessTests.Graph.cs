using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

public sealed partial class PlcNetworkAccessTests
{
    private void StageRungs(string block, params (string Read, string Write)[] networks)
    {
        var document = XDocument.Load(Path.Combine(Root, Rungs + "no.xml"));
        var fc = document.Descendants("SW.Blocks.FC").Single();
        fc.Element("AttributeList")!.Element("Name")!.Value = block;
        var original = fc.Descendants("SW.Blocks.CompileUnit").Single();
        foreach (var (read, write) in networks)
        {
            var unit = new XElement(original);
            var operands = unit.Descendants().Where(element => element.Name.LocalName == "Component").ToArray();
            void SetComponents(XElement operand, string path) =>
                operand.ReplaceWith(path.Split('/').Select(name => new XElement(operand.Name, new XAttribute("Name", name))));
            SetComponents(operands[0], read);
            SetComponents(operands[1], write);
            original.AddBeforeSelf(unit);
        }
        original.Remove();
        int id = 0;
        foreach (var attribute in document.Descendants().Attributes("ID")) attribute.Value = (id++).ToString("X");
        document.Save(Path.Combine(directory, block + ".xml"));
    }

    private void StageCaller(string caller, string callee)
    {
        var document = XDocument.Load(Path.Combine(Root, Rungs + "call-fc-empty.xml"));
        document.Descendants("SW.Blocks.FC").Single().Element("AttributeList")!.Element("Name")!.Value = caller;
        document.Descendants().Single(element => element.Name.LocalName == "CallInfo").SetAttributeValue("Name", callee);
        document.Save(Path.Combine(directory, caller + ".xml"));
    }

    [Fact]
    public void Real_format_trace_follows_network_hops_stops_cycles_and_pages_after_traversal()
    {
        StageRungs("First", ("A", "B"));
        StageRungs("Second", ("Unrelated", "Other"), ("B", "C"));
        StageRungs("Feedback", ("C", "A"));
        var trace = Query("trace", "\"A\"");
        var hops = trace["rows"]!.AsArray();
        Assert.Contains("same network", (string)trace["scope"]!);
        Assert.Equal(1, (int?)trace["cyclesStopped"]);
        Assert.False((bool)trace["truncated"]!);
        Assert.DoesNotContain(hops, hop => (string?)hop!["to"] == "\"Other\"");
        void Hop(int depth, string from, string to, string block, int network)
        {
            var hop = Assert.Single(hops, row => (int?)row!["depth"] == depth)!;
            Assert.Equal(from, (string?)hop["from"]);
            Assert.Equal(to, (string?)hop["to"]);
            Assert.Equal(block + ".xml", (string?)hop["block"]);
            Assert.Equal(block, (string?)hop["blockName"]);
            Assert.Equal(network, (int?)hop["network"]);
            Assert.Equal(network - 1, (int?)hop["networkIndex"]);
            Assert.Equal("assign", (string?)hop["viaWriteKind"]);
        }
        Hop(1, "\"A\"", "\"B\"", "First", 1);
        Hop(2, "\"B\"", "\"C\"", "Second", 2);
        Hop(3, "\"C\"", "\"A\"", "Feedback", 1);
        var page = PlcOfflineReferences.Analyze(directory, "trace", "\"A\"", 2, 1, 1);
        Assert.Equal(2, (int?)page["rowCount"]);
        Assert.True((bool)page["truncated"]!);
        Assert.True(JsonNode.DeepEquals(hops[1], Assert.Single(page["rows"]!.AsArray())));
    }

    [Fact]
    public void Mixed_case_paths_follow_whole_components_and_close_the_trace_cycle()
    {
        StageRungs("First", ("Root/Field.More", "Output"));
        StageRungs("Back", ("output", "ROOT"));
        var trace = Query("trace", "\"root\"");
        Assert.Equal(2, (int?)trace["rowCount"]);
        Assert.Equal(1, (int?)trace["cyclesStopped"]);
        Assert.Equal(new[] { "First", "Back" }, trace["rows"]!.AsArray().Select(h => (string?)h!["blockName"]));
        Assert.Single(Query("references", "\"rOoT\".\"fIeLd.MoRe\"")["rows"]!.AsArray());
        Assert.Empty(Query("accesses", "\"Root\".\"Field\"")["rows"]!.AsArray());
        Assert.Equal("First", (string?)Assert.Single(Query("impact", "\"rOoT\"")["rows"]!.AsArray())!["blockName"]);
        Assert.DoesNotContain(Query("writeOnly")["rows"]!.AsArray(), r => (string?)r!["symbol"] == "\"Output\"");
    }

    [Theory]
    [InlineData("Writer")]
    [InlineData("Writer.xml")]
    [InlineData("\"Output\"")]
    public void Real_format_impact_finds_reader_networks_and_transitive_call_sites(string target)
    {
        StageRungs("Writer", ("Input", "Output"));
        StageRungs("Reader", ("Other", "Noise"), ("Output", "Echo"));
        StageCaller("Dispatch", "Writer");
        StageCaller("Main", "Dispatch");
        StageCaller("Poll", "Reader");
        StageCaller("Scan", "Poll");
        var rows = Query("impact", target)["rows"]!.AsArray();
        const string symbol = "\"Output\"";
        void Site(string kind, string block, int network, params string[] path)
        {
            var site = Assert.Single(rows, r => (string?)r!["kind"] == kind && (string?)r["blockName"] == block)!;
            Assert.Equal(block + ".xml", (string?)site["block"]);
            Assert.Equal(network, (int?)site["network"]);
            Assert.Equal(network - 1, (int?)site["networkIndex"]);
            Assert.Equal(path, site["path"]!.AsArray().Select(node => (string)node!));
        }
        if (target == symbol)
        {
            Site("reader", "Reader", 2, symbol, "Reader.xml");
            Site("caller", "Poll", 1, symbol, "Reader.xml", "Poll.xml");
            Site("caller", "Scan", 1, symbol, "Reader.xml", "Poll.xml", "Scan.xml");
        }
        else
        {
            Site("reader", "Reader", 2, "Writer.xml", symbol, "Reader.xml");
            Site("caller", "Dispatch", 1, "Writer.xml", "Dispatch.xml");
            Site("caller", "Main", 1, "Writer.xml", "Dispatch.xml", "Main.xml");
        }
        Assert.Equal(3, rows.Count);
        var page = PlcOfflineReferences.Analyze(directory, "impact", target, 3, 1, 1);
        Assert.True((bool)page["hasMore"]!);
        Assert.Equal(3, (int?)page["rowCount"]);
        Assert.True(JsonNode.DeepEquals(rows[1], Assert.Single(page["rows"]!.AsArray())));
        var shallow = PlcOfflineReferences.Analyze(directory, "impact", target, 1, 1, 1);
        Assert.True((bool)shallow["truncated"]!);
        Assert.Equal(target == symbol ? 1 : 2, (int?)shallow["rowCount"]);
        Assert.Equal(target == symbol ? 0 : 1, shallow["rows"]!.AsArray().Count);
    }

    [Fact]
    public void Real_format_trace_expands_converging_symbols_once_without_reporting_a_cycle()
    {
        var networks = new List<(string, string)>();
        for (int i = 0; i < 14; i++)
        {
            networks.Add(("Stage" + i, "Left" + i));
            networks.Add(("Stage" + i, "Right" + i));
            networks.Add(("Left" + i, "Stage" + (i + 1)));
            networks.Add(("Right" + i, "Stage" + (i + 1)));
        }
        StageRungs("Converging", networks.ToArray());
        var trace = PlcOfflineReferences.Analyze(directory, "trace", "\"Stage0\"", 50, 0, 100);
        Assert.False((bool)trace["truncated"]!);
        Assert.Equal(0, (int?)trace["cyclesStopped"]);
        Assert.Equal(networks.Count, (int?)trace["rowCount"]);
        Assert.Contains(trace["rows"]!.AsArray(), hop => (string?)hop!["to"] == "\"Stage14\"" && (int?)hop["depth"] == 28);
    }

    [Theory]
    [InlineData("trace")]
    [InlineData("impact")]
    public void Real_format_graph_queries_distinguish_absent_symbols_and_missing_blocks(string action)
    {
        Stage(TagTable);
        Assert.Empty(Query(action, "\"Missing\"")["rows"]!.AsArray());
        if (action == "impact")
            Assert.Contains("Target not found", Assert.ThrowsAny<ArgumentException>(() => Query(action, "Missing")).Message);
    }

    [Theory]
    [InlineData("D.B/s\"q/x", "D.B/s\"q")]
    [InlineData("D.B/s\"q", "D.B/s\"q/x")]
    [InlineData("D.B/s\"q/x", "D.B")]
    [InlineData("D.B", "D.B/s\"q/x")]
    public void Real_format_graph_links_reads_of_parent_and_member_in_both_directions(string written, string read)
    {
        StageRungs("Writer", ("Input", written));
        StageRungs("Reader", (read, "Output"));
        StageRungs("Other", ("D/B/s\"q/x", "WrongRoot"), ("D.B\"extra/s\"q", "WrongPrefix"));
        if (written.Contains('/')) StageRungs("Sibling", ("D.B/Other", "WrongSibling"));
        string symbol = string.Join(".", written.Split('/').Select(s => "\"" + s.Replace("\"", "\"\"") + "\""));
        var hops = Query("trace", "\"Input\"")["rows"]!.AsArray();
        var link = Assert.Single(hops, row => (int?)row!["depth"] == 2)!;
        Assert.Equal(symbol, (string?)link["from"]);
        Assert.Equal("\"Output\"", (string?)link["to"]);
        foreach (var target in new[] { symbol, "Writer" })
        {
            var reader = Assert.Single(Query("impact", target)["rows"]!.AsArray())!;
            Assert.Equal("Reader.xml", (string?)reader["block"]);
            Assert.Equal("reader", (string?)reader["kind"]);
        }
    }

    [Fact]
    public void Real_format_trace_requires_distinct_read_and_write_occurrences_for_an_InOut_self_hop()
    {
        string path = Stage(Rungs + "call-fb.xml");
        var trace = Query("trace", "\"StateValue\"");
        Assert.Equal(0, (int?)trace["cyclesStopped"]);
        Assert.Equal("callOutput", (string?)Assert.Single(trace["rows"]!.AsArray())!["viaWriteKind"]);
        var xml = XDocument.Load(path);
        xml.Descendants().Single(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "CommandValue")
            .SetAttributeValue("Name", "StateValue");
        xml.Save(path);
        StageRungs("Feedback", ("StateValue", "StateValue"));
        trace = Query("trace", "\"StateValue\"");
        Assert.Equal(1, (int?)trace["cyclesStopped"]);
        var self = trace["rows"]!.AsArray().Where(hop => (string?)hop!["to"] == "\"StateValue\"");
        Assert.Equal(new[] { "assign", "callInOut" }, self.Select(hop => (string)hop!["viaWriteKind"]!).OrderBy(kind => kind));
        xml.Descendants().Single(e => e.Name.LocalName == "Component" && (string?)e.Attribute("Name") == "ResultValue")
            .SetAttributeValue("Name", "StateValue");
        xml.Save(path);
        trace = Query("trace", "\"StateValue\"");
        Assert.Equal(1, (int?)trace["cyclesStopped"]);
        var call = trace["rows"]!.AsArray().Where(hop => (string?)hop!["block"] == "call-fb.xml");
        Assert.Equal(new[] { "callInOut", "callOutput" }, call.Select(hop => (string)hop!["viaWriteKind"]!).OrderBy(kind => kind));
    }

    [Fact]
    public void Real_format_block_impact_excludes_its_own_reads_and_stops_a_call_cycle()
    {
        StageRungs("Writer", ("Input", "X"), ("X", "Y"));
        StageCaller("A", "B");
        StageCaller("B", "A");
        StageRungs("Reader", ("X", "Output"));
        var sites = Query("impact", "Writer")["rows"]!.AsArray();
        Assert.Equal("Reader.xml", (string?)Assert.Single(sites)!["block"]);
        var cycle = Query("impact", "A");
        Assert.False((bool)cycle["truncated"]!);
        Assert.Equal(1, (int?)cycle["cyclesStopped"]);
        Assert.Equal(2, (int?)cycle["rowCount"]);
        Assert.Equal(new[] { "A.xml", "B.xml", "A.xml" }, cycle["rows"]![1]!["path"]!.AsArray().Select(node => (string)node!));
    }

    [Theory]
    [InlineData("impact")]
    [InlineData("trace")]
    public void Real_format_graph_bounds_rows_before_paging(string action)
    {
        void Fanout(int size) => StageRungs("Fanout", Enumerable.Range(0, size).Select(i => ("Input", "Output" + i)).ToArray());
        Fanout(2000);
        var full = PlcOfflineReferences.Analyze(directory, action, "\"Input\"", 1, 1999, 1);
        Assert.False((bool)full["truncated"]!);
        Assert.Equal(2000, (int?)full["rowCount"]);
        Fanout(2001);
        var page = PlcOfflineReferences.Analyze(directory, action, "\"Input\"", 1, 1999, 1);
        Assert.True((bool)page["truncated"]!);
        Assert.Equal(2000, (int?)page["rowCount"]);
        Assert.Equal(2000, (int?)Assert.Single(page["rows"]!.AsArray())!["network"]);
        Assert.False((bool)page["hasMore"]!);
    }

    [Theory]
    [InlineData("impact", 1)]
    [InlineData("trace", 0)]
    public void Real_format_graph_bounds_visits_even_when_networks_yield_few_rows(string action, int expectedRows)
    {
        void StageReads(int size)
        {
            var statements = Enumerable.Range(0, size).Select(i =>
                "<Access Scope='LocalVariable'><Symbol><Component Name='Temp'/></Symbol></Access><Token Text=':='/>" +
                $"<Access Scope='GlobalVariable'><Symbol><Component Name='Input'/><Component Name='M{i}'/></Symbol></Access><Token Text=';'/>");
            WriteNetwork("ManyReads", "SCL", "<StructuredText xmlns='http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4'>" +
                string.Concat(statements) + "</StructuredText>");
        }
        // Impact also visits the starting symbol before its reader sites.
        StageReads(action == "impact" ? 9999 : 10000);
        var full = Query(action, "\"Input\"");
        Assert.False((bool)full["truncated"]!);
        Assert.Equal(expectedRows, (int?)full["rowCount"]);
        StageReads(10001);
        var result = Query(action, "\"Input\"");
        Assert.True((bool)result["truncated"]!);
        Assert.Equal(expectedRows, (int?)result["rowCount"]);
    }
}
