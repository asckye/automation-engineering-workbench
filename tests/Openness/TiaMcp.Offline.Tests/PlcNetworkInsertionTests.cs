using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.V4.Domain;
using TiaMcp.PlcWorker.ModelContextProtocol;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    // PatchPlcBlockDocument insertBlockCallNetwork (issue #48) and the network preservation proof of ImportPlcBlockVerified.
    public sealed class PlcNetworkInsertionTests
    {
        private static readonly string Fixtures = Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
            "tests", "Openness", "TiaMcp.Offline.Tests", "Fixtures", "NetworkInsert");
        private static readonly string Main = File.ReadAllText(Path.Combine(Fixtures, "Main.xml"));
        private static readonly string CalleePath = Path.Combine(Fixtures, "FB5.xml");

        private static string Hash(string xml) => PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(PlcDocumentEditing.Parse(xml)));

        private static JsonObject Change(int position = 2)
        {
            var change = new JsonObject {
                ["action"] = "insertBlockCallNetwork", ["position"] = position, ["calleeName"] = "FB5", ["calleeType"] = "FB", ["instanceDb"] = "DB5",
                ["inputs"] = new JsonObject {
                    ["Start"] = new JsonObject { ["global"] = new JsonArray("DB_Line", "Start") },
                    ["Count"] = new JsonObject { ["global"] = new JsonArray("DB_Line", "Count") } },
                ["outputs"] = new JsonObject { ["Done"] = new JsonObject { ["global"] = new JsonArray("DB_Line", "Done") } },
                ["title"] = "Call FB5", ["culture"] = "en-US", ["calleeFilePath"] = CalleePath
            };
            return change;
        }

        private static (string Xml, JsonObject Report) Insert(string xml, params JsonObject[] changes)
        {
            var (edited, report) = PlcNetworkInsertion.Patch(xml, new JsonArray(changes).ToJsonString(), Hash(xml));
            return (edited, report!);
        }

        private static XElement[] Networks(string xml) => PlcDocumentEditing.Networks(XDocument.Parse(xml));

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void Insert_keeps_every_existing_network_byte_identical(int position)
        {
            var (edited, report) = Insert(Main, Change(position));
            var before = Networks(Main);
            var after = Networks(edited);
            Assert.Equal(before.Length + 1, after.Length);
            Assert.Equal(before.Select(n => n.ToString()), after.Where((_, i) => i != position).Select(n => n.ToString()));

            var ids = XDocument.Parse(edited).Descendants().Attributes("ID").Select(a => a.Value).ToArray();
            Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Contains(after[position].Attribute("ID")!.Value, ids);
            Assert.DoesNotContain(after[position].Attribute("ID")!.Value, before.Select(n => n.Attribute("ID")!.Value));

            var call = after[position].Descendants().Single(e => e.Name.LocalName == "CallInfo");
            Assert.Equal(("FB5", "FB"), ((string?)call.Attribute("Name"), (string?)call.Attribute("BlockType")));
            var instance = call.Elements().Single(e => e.Name.LocalName == "Instance");
            Assert.Equal("GlobalVariable", (string?)instance.Attribute("Scope"));
            Assert.Equal("DB5", (string?)instance.Elements().Single().Attribute("Name"));
            Assert.Equal("LAD", PlcDocumentEditing.Value(PlcDocumentEditing.Child(after[position], "AttributeList"), "ProgrammingLanguage"));
            Assert.Contains(after[position].Descendants(), e => e.Name.LocalName == "Powerrail");

            Assert.Equal(position, (int)report["insertedIndex"]!);
            Assert.Equal(2, (int)report["unchangedNetworks"]!);
            Assert.Equal("FB03 [DB3]", (string?)report["networksBefore"]![1]!["calls"]);
            Assert.Equal("FB5 [DB5]", (string?)report["networksAfter"]![position]!["calls"]);
            Assert.Equal("Call FB5", (string?)report["networksAfter"]![position]!["title"]);
            Assert.Equal(Hash(edited), (string?)report["documentFingerprint"]);
        }

        [Fact]
        public void Call_lists_every_callee_parameter_in_interface_order_and_wires_only_the_given_pins()
        {
            var (edited, report) = Insert(Main, Change());
            var network = Networks(edited)[2];
            var parameters = network.Descendants().Where(e => e.Name.LocalName == "Parameter")
                .Select(p => ((string?)p.Attribute("Name"), (string?)p.Attribute("Section"), (string?)p.Attribute("Type"))).ToArray();
            Assert.Equal(new (string?, string?, string?)[] { ("Start", "Input", "Bool"), ("Speed", "Input", "Int"), ("Done", "Output", "Bool"),
                ("Count", "InOut", "DInt") }, parameters);
            var wired = network.Descendants().Where(e => e.Name.LocalName == "NameCon").Select(e => (string?)e.Attribute("Name")).ToArray();
            Assert.DoesNotContain("Speed", wired);
            Assert.Contains("Count", wired);
            Assert.Equal(new[] { "Speed" }, report["unconnectedPins"]!.AsArray().Select(p => (string?)p!["name"]));
        }

        // FB_B2_Fbd.xml is a real V21 export that calls FB_B2_Scl; its CallInfo shows the parameter shape TIA writes and reads back.
        [Fact]
        public void Call_parameters_have_the_shape_of_a_real_V21_export()
        {
            string samples = Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
                "tests", "Host", "TiaMcp.FoundationHost.Tests", "Fixtures", "SimaticSd", "21-xml");
            static (string?, string?, string?)[] Shape(XElement info) => info.Elements().Where(e => e.Name.LocalName == "Parameter")
                .Select(p => ((string?)p.Attribute("Name"), (string?)p.Attribute("Section"), (string?)p.Attribute("Type"))).ToArray();
            var real = XDocument.Load(Path.Combine(samples, "FB_B2_Fbd.xml")).Descendants().Single(e => e.Name.LocalName == "CallInfo"
                && (string?)e.Attribute("Name") == "FB_B2_Scl");
            var change = new JsonObject { ["action"] = "insertBlockCallNetwork", ["position"] = 0, ["calleeName"] = "FB_B2_Scl", ["calleeType"] = "FB",
                ["instanceDb"] = "FB_B2_Scl_DB",
                ["inputs"] = new JsonObject { ["Enable"] = new JsonObject { ["global"] = new JsonArray("DB_B2_Std", "Ready") } },
                ["calleeFilePath"] = Path.Combine(samples, "FB_B2_Scl.xml") };
            var (edited, _) = Insert(Main, change);
            var generated = Networks(edited)[0].Descendants().Single(e => e.Name.LocalName == "CallInfo");
            Assert.Equal(Shape(real), Shape(generated));
            Assert.Equal(generated.Elements().Select(e => e.Name.LocalName), new[] { "Instance", "Parameter", "Parameter" });
        }

        [Fact]
        public void A_V21_1_export_header_is_accepted()
        {
            string xml = Main.Replace("<Engineering version=\"V21\" />", "<Engineering version=\"V21.1\" />");
            Assert.Equal(3, Networks(Insert(xml, Change()).Xml).Length);
        }

        [Fact]
        public void Patched_document_passes_import_validation_and_renders_the_new_call()
        {
            var (edited, _) = Insert(Main, Change(1));
            PlcDocumentEditing.ParseBlockImport(edited);
            PlcDocumentEditing.PrepareImport(Main, edited, new JsonArray());
            string text = LadTextRenderer.Render(edited);
            Assert.Contains("FB5", text, StringComparison.Ordinal);
            Assert.Contains("FB03", text, StringComparison.Ordinal);
            Assert.True(text.IndexOf("FB5", StringComparison.Ordinal) < text.IndexOf("FB03", StringComparison.Ordinal));
        }

        [Fact]
        public void Domain_selector_reads_the_insert_and_routes_it_through_the_same_patch()
        {
            string json = new JsonArray(Change()).ToJsonString();
            var edits = DomainValidation.Read<BlockEdit[]>(json);
            var edit = Assert.IsType<NetworkInsertEdit>(Assert.Single(edits));
            Assert.Equal(("FB5", "FB", "DB5", 2), (edit.CalleeName, edit.CalleeType, edit.InstanceDb, edit.Position));
            Assert.Equal(PlcNetworkInsertion.Patch(Main, json, Hash(Main)).Xml, DomainValidation.BlockEdits(edits, Main, Hash(Main)));
        }

        [Theory]
        [InlineData("V20", "Engineering version")]
        [InlineData("SCL", "ProgrammingLanguage is LAD")]
        [InlineData("noInstanceDb", "instanceDb")]
        [InlineData("fcWithInstanceDb", "An FC call has no instance DB")]
        [InlineData("positionHigh", "position must be 0..2")]
        [InlineData("positionNegative", "position must be 0..2")]
        [InlineData("unknownPin", "Pin Speedx is not an Input, Output or InOut member of FB5")]
        [InlineData("wrongDirection", "Pin Speed of FB5 is Input")]
        [InlineData("libraryBound", "Library-connected blocks")]
        [InlineData("instanceDb", "not available for an instance DB")]
        [InlineData("combined", "must be the only change")]
        [InlineData("unknownCulture", "culture fr-FR does not occur")]
        [InlineData("badOperand", "inputs.Start is not an operand")]
        [InlineData("wrongCallee", "not FB FB6")]
        [InlineData("literalOutput", "Output pin Done needs a global or local symbol operand")]
        [InlineData("enPin", "en and eno are wired by the network")]
        [InlineData("noCallee", "calleeFilePath is required")]
        public void Refuses_out_of_scope_requests_naming_the_field(string condition, string message)
        {
            string xml = condition switch {
                "V20" => Main.Replace("<Engineering version=\"V21\" />", "<Engineering version=\"V20\" />"),
                "SCL" => Main.Replace("<ProgrammingLanguage>LAD</ProgrammingLanguage>\n      <SecondaryType>",
                    "<ProgrammingLanguage>SCL</ProgrammingLanguage>\n      <SecondaryType>"),
                "libraryBound" => Main.Replace("<Name>Main</Name>", "<LibraryTypeGuid>some-guid</LibraryTypeGuid><Name>Main</Name>"),
                "instanceDb" => File.ReadAllText(Path.Combine(TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory),
                    "content", "reference", "samples", "aew-sample-v21", "blocks", "FB_B2_Fbd_DB.xml")),
                _ => Main
            };
            Assert.NotEqual(condition is "V20" or "SCL" or "libraryBound" or "instanceDb", xml == Main);
            var change = Change();
            var changes = new[] { change };
            switch (condition)
            {
                case "noInstanceDb": change.Remove("instanceDb"); break;
                case "fcWithInstanceDb": change["calleeType"] = "FC"; break;
                case "noCallee": change.Remove("calleeFilePath"); break;
                case "positionHigh": change["position"] = 3; break;
                case "positionNegative": change["position"] = -1; break;
                case "unknownPin": change["inputs"]!.AsObject()["Speedx"] = new JsonObject { ["global"] = new JsonArray("Speed") }; break;
                case "wrongDirection": change["outputs"]!.AsObject()["Speed"] = new JsonObject { ["global"] = new JsonArray("X") }; break;
                case "combined":
                    changes = new[] { change, new JsonObject { ["action"] = "setBlockText", ["field"] = "Title", ["culture"] = "en-US",
                        ["expectedValue"] = "Main Program Sweep (Cycle)", ["value"] = "Main" } };
                    break;
                case "unknownCulture": change["culture"] = "fr-FR"; break;
                case "badOperand": change["inputs"]!.AsObject()["Start"] = new JsonObject { ["global"] = "DB_Line" }; break;
                case "wrongCallee": change["calleeName"] = "FB6"; change["calleeFilePath"] = CalleePath; break;
                case "literalOutput":
                    change["outputs"]!.AsObject()["Done"] = new JsonObject { ["literal"] = new JsonObject { ["type"] = "Bool", ["value"] = "TRUE" } };
                    break;
                case "enPin": change["inputs"]!.AsObject()["EN"] = new JsonObject { ["global"] = new JsonArray("X") }; break;
            }
            var error = Record.Exception(() => PlcNetworkInsertion.Patch(xml, new JsonArray(changes).ToJsonString(), Hash(xml)));
            Assert.NotNull(error);
            Assert.True(error is ArgumentException or InvalidOperationException or NotSupportedException, error.GetType().Name);
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
            if (error is ArgumentException or NotSupportedException)
                Assert.StartsWith("/changes/", ((ArgumentException)error.InnerException!).ParamName, StringComparison.Ordinal);
        }

        [Fact]
        public void Verified_import_proves_the_original_networks_after_readback()
        {
            var (candidate, _) = Insert(Main, Change(1));
            var folder = Path.Combine(Path.GetTempPath(), "tia-network-insert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string current = Main;
                void Export(string path) => File.WriteAllText(path, current);
                void Import(string path) => current = File.ReadAllText(path);
                var preview = new JsonObject();
                PlcVerifiedImport.Execute(candidate, "binding-A", folder, true, "", Export, Import, () => { }, preview);
                var plan = preview["networkPreservation"]!;
                Assert.Equal(2, (int)plan["unchangedNetworks"]!);
                Assert.Equal(new[] { 1 }, plan["insertedNetworks"]!.AsArray().Select(n => (int)n!));
                string token = (string)preview["token"]!;

                var applied = new JsonObject();
                PlcVerifiedImport.Execute(candidate, "binding-A", folder, false, token, Export, Import, () => { }, applied);
                Assert.True((bool)applied["verificationSuccess"]!);
                Assert.Empty(applied["networkPreservation"]!["changedNetworks"]!.AsArray());
                Assert.Equal(2, (int)applied["networkPreservation"]!["unchangedNetworks"]!);

                // TIA changed the original lamp network during the import: verification fails and names that network.
                current = Main;
                var changed = new JsonObject();
                PlcVerifiedImport.Execute(candidate, "binding-A", folder, false, token, Export,
                    path => current = File.ReadAllText(path).Replace("Line_Lamp", "Line_Horn"), () => { }, changed);
                Assert.False((bool)changed["verificationSuccess"]!);
                Assert.Equal("DocumentReadbackMismatch", (string?)changed["status"]);
                // The document difference stays; the changed original network is named beside it.
                Assert.EndsWith("; network 0 (original 0): changed", (string?)changed["readbackDifference"], StringComparison.Ordinal);
                Assert.Equal(new[] { "network 0 (original 0): changed" },
                    changed["networkPreservation"]!["changedNetworks"]!.AsArray().Select(n => (string?)n));
                Assert.NotNull(changed["cleanupRequired"]);
            }
            finally { Directory.Delete(folder, true); }
        }

        [Fact]
        public void Verified_import_reports_no_preservation_when_the_file_also_edits_an_original_network()
        {
            var (inserted, _) = Insert(Main, Change(2));
            string candidate = inserted.Replace("Lamp follows the start button", "Lamp follows start");
            var folder = Path.Combine(Path.GetTempPath(), "tia-network-insert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var preview = new JsonObject();
                PlcVerifiedImport.Execute(candidate, "binding-A", folder, true, "", path => File.WriteAllText(path, Main), _ => { }, () => { }, preview);
                Assert.False((bool)preview["networkPreservation"]!["available"]!);
                Assert.Contains("Original network 0", (string?)preview["networkPreservation"]!["reason"], StringComparison.Ordinal);
            }
            finally { Directory.Delete(folder, true); }
        }

        // The backup is exported WithDefaults | WithReadOnly (informative call attributes); the candidate comes from an ExportOptions.None export.
        private static string WithReadOnly(string xml) => xml
            .Replace("<CallInfo Name=\"FB03\" BlockType=\"FB\">", "<CallInfo Name=\"FB03\" BlockType=\"FB\">"
                + "<IntegerAttribute Name=\"BlockNumber\" Informative=\"true\" SystemDefined=\"true\">3</IntegerAttribute>"
                + "<DateAttribute Name=\"ParameterModifiedTS\" Informative=\"true\" SystemDefined=\"true\">2026-12-01T10:00:00</DateAttribute>")
            .Replace("<Parameter Name=\"Enable\" Section=\"Input\" Type=\"Bool\" />", "<Parameter Name=\"Enable\" Section=\"Input\" Type=\"Bool\">"
                + "<StringAttribute Name=\"InterfaceFlags\" Informative=\"true\" SystemDefined=\"true\">S7_Visible</StringAttribute></Parameter>");

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Preservation_proof_compares_a_read_only_backup_with_a_none_export_candidate(bool originalChanged)
        {
            string backup = WithReadOnly(Main);
            Assert.NotEqual(Main, backup);
            var (candidate, _) = Insert(Main, Change(2));
            var folder = Path.Combine(Path.GetTempPath(), "tia-network-insert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string current = backup, none = Main;
                void Export(string path) => File.WriteAllText(path, current);
                void ExportNone(string path) => File.WriteAllText(path, none);
                void Import(string path)
                {
                    none = File.ReadAllText(path);
                    current = WithReadOnly(none);
                    if (originalChanged) current = current.Replace("Line_Lamp", "Line_Horn");
                }
                var preview = new JsonObject();
                PlcVerifiedImport.Execute(candidate, "binding-A", folder, true, "", Export, Import, () => { }, preview, exportNone: ExportNone);
                var plan = preview["networkPreservation"]!;
                Assert.True((bool)plan["available"]!);
                Assert.Equal(2, (int)plan["unchangedNetworks"]!);
                Assert.Equal(new[] { 2 }, plan["insertedNetworks"]!.AsArray().Select(n => (int)n!));

                var applied = new JsonObject();
                PlcVerifiedImport.Execute(candidate, "binding-A", folder, false, (string)preview["token"]!, Export, Import, () => { }, applied,
                    exportNone: ExportNone);
                Assert.Equal("candidateWithNone", (string?)applied["comparison"]!["method"]);
                Assert.Equal(!originalChanged, (bool)applied["verificationSuccess"]!);
                var changed = applied["networkPreservation"]!["changedNetworks"]!.AsArray().Select(n => (string?)n).ToArray();
                if (originalChanged)
                {
                    Assert.Equal(new[] { "network 0 (original 0): changed" }, changed);
                    // The None readback alone matches the candidate; only the network proof fails the verification.
                    Assert.Null(applied["comparison"]!["reason"]);
                    Assert.EndsWith("network 0 (original 0): changed", (string?)applied["readbackDifference"], StringComparison.Ordinal);
                }
                else Assert.Empty(changed);
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
