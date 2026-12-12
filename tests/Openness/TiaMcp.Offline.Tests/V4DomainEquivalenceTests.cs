using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Domain;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.Runtime;

namespace TiaMcp.Offline.Tests
{
    public sealed class V4DomainEquivalenceTests : IDisposable
    {
        private readonly string directory = Path.Combine(AppContext.BaseDirectory, "domain-equivalence-" + Guid.NewGuid().ToString("N"));
        private const string Xml = "<Document><SW.Blocks.FC ID='0'><AttributeList><Name>Main</Name><Interface><Sections><Section Name='Input'><Member Name='Speed' Datatype='Int'><StartValue>1</StartValue></Member></Section></Sections></Interface></AttributeList><ObjectList><MultilingualText CompositionName='Title'><ObjectList><MultilingualTextItem><AttributeList><Culture>en-US</Culture><Text>Old</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText><SW.Blocks.CompileUnit ID='1'><AttributeList/><ObjectList><MultilingualText CompositionName='Comment'><ObjectList><MultilingualTextItem><AttributeList><Culture>en-US</Culture><Text>Old</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";
        public V4DomainEquivalenceTests()
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "template.xml"), "<Document><Name>{{Name}}</Name></Document>");
        }
        public void Dispose() => Directory.Delete(directory, true);
        public sealed class MappingFixture { public int Value { get; set; } public int Lower { get; set; } public int Upper { get; set; } public int Mask { get; set; } public int ReadOnly => 1; }

        // Appendix B: each row is a current-parser sample after the section-2 casing /
        // field conversion. Rejections here are legacy decisions; new closed-boundary
        // restrictions are tested separately, rather than called parser equivalence.
        public static IEnumerable<object[]> Samples()
        {
            var rows = new (string Family, string Source, string Good, string Bad)[]
            {
                ("Artifact", "src/Core/Shared/ImportDependencyPlanner.cs:32", """[{"id":"B","dependencies":["A"]},{"id":"A"}]""",
                    """[{"id":"A"},{"id":"a"}]"""),
                ("Artifact", "src/Core/Shared/ImportDependencyPlanner.cs:47", """[{"id":"A","target":"Z","priority":3},{"id":"B","priority":-1}]""",
                    """[{"id":"A","dependencies":["B"]},{"id":"B","dependencies":["A"]}]"""),
                ("Artifact", "src/Core/Shared/ImportDependencyPlanner.cs:54", """[{"id":"A","dependencies":[]}]""",
                    """[{"id":"A","dependencies":["missing"]}]"""),
                ("Network", "src/Core/Logic/ModelContextProtocol/Builders/HardwareNetworkPlanValidator.cs:78", """{"operations":[{"type":"EnsureSubnet","anchorDeviceItemPath":"PLC_1/CPU_1","subnetName":"PN_1","subnetType":"PN/IE","ip":"192.168.1.2","mask":"255.255.255.0"}]}""", """{"operations":[{"type":"EnsureSubnet","anchorDeviceItemPath":"CPU","subnetName":"PN_1","subnetType":"PN"}]}"""),
                ("Network", "src/Core/Logic/ModelContextProtocol/Builders/HardwareNetworkPlanValidator.cs:91",
                    """{"operations":[{"type":"AttachDeviceNodeToSubnet","deviceItemPath":"PLC_1/CPU_1","subnetName":"PN_1","interfaceIndex":0}]}""",
                        """{"operations":[{"type":"AttachDeviceNodeToSubnet","deviceItemPath":"PLC_1/CPU_1","subnetName":"PN_1","interfaceIndex":-1}]}"""),
                ("Network", "src/Core/Logic/ModelContextProtocol/Builders/HardwareNetworkPlanValidator.cs:107",
                    """{"operations":[{"type":"SetPlcCpuSettings","cpuPath":"PLC_1/CPU_1","settings":{"exactAttributes":{"Name":"PLC_1"}}}]}""",
                        """{"operations":[{"type":"SetPlcCpuSettings","cpuPath":"PLC_1/CPU_1","settings":{"exactAttributes":{"ip":"a"}}}]}"""),
                ("BlockEdit", "src/Core/Logic/ModelContextProtocol/Builders/PlcDocumentEditing.cs:166",
                    """[{"action":"setBlockText","field":"Title","culture":"en-US","expectedValue":"Old","value":"New & safe"}]""",
                        """[{"action":"setBlockText","field":"Title","culture":"en-US","expectedValue":"stale","value":"New"}]"""),
                ("BlockEdit", "src/Core/Logic/ModelContextProtocol/Builders/PlcDocumentEditing.cs:198",
                    """[{"action":"setNetworkText","networkIndex":0,"field":"Comment","culture":"en-US","expectedValue":"Old","value":"New"}]""",
                        """[{"action":"setNetworkText","networkIndex":1,"field":"Comment","culture":"en-US","expectedValue":"Old","value":"New"}]"""),
                ("BlockEdit", "src/Core/Logic/ModelContextProtocol/Builders/PlcDocumentEditing.cs:188",
                    """[{"action":"setMemberStartValue","section":"Input","memberPath":"Speed","expectedValue":"1","value":"2"}]""",
                        """[{"action":"setMemberStartValue","section":"Input","memberPath":"Missing","expectedValue":"1","value":"2"}]"""),
                ("BlockEdit", "src/Core/Logic/ModelContextProtocol/Builders/PlcDocumentEditing.cs:171",
                    """[{"action":"setMemberComment","section":"Input","memberPath":"Speed","culture":"en-US","expectedValue":"","value":""}]""",
                        """[{"action":"setMemberComment","section":"Input","memberPath":"Missing","culture":"en-US","expectedValue":"","value":"New"}]"""),
                ("TemplateRow", "src/Core/Logic/ModelContextProtocol/Builders/PlcTemplateExpansion.cs:21",
                    """[{"fileName":"FC_1.xml","values":{"Name":"FC_1 & A"}}]""", """[{"fileName":"../FC_1.xml","values":{"Name":"FC_1"}}]"""),
                ("PlcAliasRow", "src/Core/Logic/ModelContextProtocol/Builders/PlcAliasAlarmBuilder.cs:14",
                    """[{"source":["Input"],"destination":["DB","Alarm"],"acknowledge":["Ack"],"invert":true}]""",
                        """[{"source":["Input[0]"],"destination":["DB","Alarm"]}]"""),
                ("PlcSimScenario", "src/Core/Logic/Runtime/PlcSimAdvancedLogic.cs:276", """{"instance":" PLC_1 ","mode":"default","steps":[{"write":{"Start":true}},{"waitMs":20},{"assert":{"Running":true},"tolerance":0.01,"note":"ready"}]}""", """{"instance":"PLC_1","steps":[{"waitMs":0}]}"""),
                ("DccPartner", "src/Core/Logic/Siemens/DccLogic.cs:99", """{"block":"B","pin":"IN1"}""", """{"block":"B"}"""),
                ("DccPartner", "src/Core/Logic/Siemens/DccLogic.cs:109", """{"chartInterface":"Input"}""", """{"chartInterface":"Input","pin":"IN1"}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:111", """{"devicePath":["PLC_1"],"itemPath":["CPU"]}""", """{"devicePath":["PLC_1"]}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:151", """{"devicePath":["PLC_1"],"itemPath":["CPU"],"secondItemPath":["Encoder"],"connectOption":"Default"}""", """{"devicePath":["PLC_1"],"itemPath":["CPU"],"secondItemPath":["Encoder"],"channelIndex":0}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:152", """{"devicePath":["PLC_1"],"itemPath":["CPU"],"channelIndex":0}""", """{"channelIndex":0}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:147", """{"devicePath":["PLC_1"],"itemPath":["CPU"],"channelType":"DigitalInput","channelIoType":"Input","channelNumber":0}""", """{"devicePath":["PLC_1"],"itemPath":["CPU"],"channelType":"DigitalInput"}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:155", """{"dbMemberPath":"DB.Axis"}""", """{"dbMemberPath":"DB.Axis","plcTagPath":"Tag"}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:156", """{"plcTagPath":"Tag"}""", """{"plcTagPath":"Tag","connectOption":"Default"}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:159", """{"inputBitAddress":0,"outputBitAddress":8,"connectOption":"Default"}""", """{"inputBitAddress":0}"""),
                ("MotionTarget", "src/Engine/Siemens/MotionProDiagClassicHmiLogic.cs:162", """{"address":0}""", """{"address":2147483648}"""),
                ("TestScope", "src/Core/Logic/Siemens/TestSuiteLogic.cs:96",
                    """[{"kind":"blocks","softwarePath":"PLC_1","groupPath":"Group"},{"kind":"deviceGroup","name":"Group"},{"kind":"project"}]""",
                        """[{"kind":"project","name":"Group"}]"""),
                ("TeamcenterItemSpec", "src/Core/Logic/Siemens/TeamcenterLogic.cs:93",
                    """{"itemName":"Project","teamcenterItemType":"T4TiaProject","teamcenterProject":["P1"]}""", """{"itemName":"Project"}"""),
                ("RevisionSpec", "src/Core/Logic/Siemens/TeamcenterLogic.cs:105", """{"revisionId":"B","comment":"new"}""", """{"revisionId":2}"""),
                ("SivarcReference", "src/Core/Logic/Siemens/SivarcLogic.cs:162",
                    """{"ProgramBlock":{"kind":"plcBlock","softwarePath":"PLC_1","path":"Blocks/FB1"},"LibraryScreen":null}""",
                        """{"ProgramBlock":{"kind":"plcBlock","path":"FB1"}}"""),
                ("DeviceSelection", "src/Core/Logic/Siemens/SivarcLogic.cs:144", """{"PLC_1":true,"HMI_1":false}""", """{"PLC_1":"true"}"""),
                ("LibrarySelection", "src/Core/Logic/Siemens/LibraryDeepLogic.cs:80", """[{"folder":" / "},{"type":" /Folder/Type/ "}]""",
                    """[{"type":"T"},{"type":"t"}]"""),
                ("DynamizationMapping", "src/Openness/Adapters/Native/Hmi/UnifiedUiModelLogic.cs:281", """[{"kind":"Simple","properties":{"Value":1}},{"kind":"Range","properties":{"Lower":0,"Upper":2}},{"kind":"Bitmask","properties":{"Mask":3}}]""", """[{"kind":"Simple","properties":{"ReadOnly":1}}]"""),
                ("XPathRule", "src/Core/Logic/ModelContextProtocol/Builders/EngineeringQualityAudit.cs:23",
                    """[{"id":"name","xpath":"//Name","minCount":0,"maxCount":2}]""", """[{"id":"name","xpath":"//Name","minCount":2,"maxCount":1}]"""),
                ("LintRules", "src/Core/Logic/ModelContextProtocol/Builders/PlcDocumentationLogic.cs:526",
                    """{"disabled":["SCL007"],"maxLineLength":80,"markers":["TODO"]}""", """{"maxLineLength":39}"""),
                ("LintRules", "src/Core/Logic/ModelContextProtocol/Builders/PlcDocumentationLogic.cs:534",
                    """{"disabled":["SCL007","scl007"],"markers":["","TODO"]}""", """{"maxNesting":51}"""),
                ("PlcSimScenario", "src/Core/Logic/Runtime/PlcSimAdvancedLogic.cs:284", """{"instance":"PLC_1","mode":"DEFAULT","steps":[{"waitMs":1}]}""",
                    """{"instance":"PLC_1","mode":"other","steps":[{"waitMs":1}]}"""),
                ("MonitoringOptions", "src/Engine/ModelContextProtocol/Tools/PlcTablesTools.cs:530", """{"pollMs":1000,"source":"watch-table-export"}""", "{"),
                ("TemplateIntent", "src/Engine/ModelContextProtocol/Tools/LibraryTools.cs:238", """{"screenType":"overview","targetRuntime":"Unified","preferredComponents":["Button"]}""", "{"),
                ("OpenPipeRequest", "src/Core/Logic/Runtime/RuntimeChannelsLogic.cs:335",
                    """{"message":"ReadTag","params":{"tags":["Tag_1"]},"clientCookie":"sample"}""",
                        """{"message":"SubscribeTag","params":{"tags":["Tag_1"]}}""")
            };
            foreach (var row in rows)
            {
                yield return new object[] { row.Family, row.Source, row.Good, true };
                yield return new object[] { row.Family, row.Source, row.Bad, false };
            }
        }

        [Theory]
        [InlineData("readOnly")]
        [InlineData("libraryBound")]
        [InlineData("duplicateSelector")]
        public void Block_edit_document_preconditions_remain_in_validation(string condition)
        {
            // PlcDocumentEditing.cs:154,214,227-231.
            const string edit = "{\"action\":\"setMemberStartValue\",\"section\":\"Input\",\"memberPath\":\"Speed\",\"expectedValue\":\"1\",\"value\":\"2\"}";
            string xml = condition == "readOnly" ? Xml.Replace("Name='Speed'", "Name='Speed' ReadOnly='true'")
                : condition == "libraryBound" ? Xml.Replace("<Name>Main</Name>", "<Name>Main</Name><LibraryTypeGuid>A</LibraryTypeGuid>") : Xml;
            string changes = "[" + edit + (condition == "duplicateSelector" ? "," + edit : "") + "]";
            string hash = PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(PlcDocumentEditing.Parse(xml)));
            Assert.NotNull(Record.Exception(() => PlcDocumentEditing.Patch(xml, changes, hash)));
            Assert.NotNull(Record.Exception(() => DomainValidation.BlockEdits(DomainValidation.Read<BlockEdit[]>(changes), xml, hash)));
        }

        [Fact]
        public void Member_comment_selector_deserializes_to_its_own_type_and_routes_through_validation()
        {
            const string json = """[{"action":"setMemberComment","section":"Input","memberPath":"Speed","culture":"en-US","expectedValue":"","value":"Speed"}]""";
            var edits = DomainValidation.Read<BlockEdit[]>(json);
            var edit = Assert.IsType<MemberCommentEdit>(edits[0]);
            Assert.Equal(("Input", "Speed", "en-US"), (edit.Section, edit.MemberPath, edit.Culture));
            string hash = PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(PlcDocumentEditing.Parse(Xml)));
            Assert.Equal(PlcDocumentEditing.Patch(Xml, json, hash), DomainValidation.BlockEdits(edits, Xml, hash));
        }

        public static IEnumerable<object[]> BlockEditSamples() => Samples().Where(row => (string)row[0] == "BlockEdit");

        private const string Feedback = """{"kind":"feedback","id":"f","command":"a","feedback":"b"}""";

        [Fact]
        public void Model_symbols_follow_the_same_naming_rules_as_write_and_assert()
        {
            string symbol = "\"Long DB\".\"" + new string('x', 130) + "\"";
            var scenario = JsonNode.Parse("""
                {"instance":"P","steps":[{"write":{}},{"assert":{}}],"plantModel":{"cycleMs":10,
                "components":[{"kind":"feedback","id":"f","command":"cmd","feedback":"fb"}]}}
                """)!;
            scenario["steps"]![0]!["write"]![symbol] = true;
            scenario["steps"]![1]!["assert"]![symbol] = true;
            scenario["plantModel"]!["components"]![0]!["command"] = symbol;
            string json = scenario.ToJsonString();
            Assert.True(DomainValidation.Contract<PlcSimScenario>().Read(json, "scenario").IsValid);
            Assert.Equal(symbol, Assert.Single(PlcSimAdvancedLogic.ParseScenario(json).PlantModel!.InputTags));
        }

        [Theory, InlineData(Feedback, 1, true), InlineData(Feedback, 10001, false), InlineData(Feedback, 0, false)]
        [InlineData("", 1, false)]
        [InlineData(Feedback + "," + Feedback, 1, false)]
        [InlineData(Feedback + """,{"id":"c","kind":"cylinder","extend":"a","retractedSensor":"b","travelMs":1}""", 1, false)]
        [InlineData("""{"kind":"cylinder","id":"c","extend":"a","travelMs":1}""", 1, false)]
        [InlineData("""{"kind":"feedback","id":" ","command":"a","feedback":"b"}""", 1, false)]
        [InlineData("""{"kind":"feedback","id":"f","command":" ","feedback":"b"}""", 1, false)]
        [InlineData("""{"kind":"feedback","id":"f","command":"a","feedback":"b","fault":"none"}""", 1, false)]
        [InlineData("""{"kind":"feedback","id":"f","command":"a","feedback":"b","onDelayMs":-1}""", 1, false)]
        [InlineData("""{"kind":"lag","id":"l","input":"u","output":"y","mode":"integrator"}""", 1, false)]
        [InlineData("""{"kind":"lag","id":"l","input":"u","output":"y","mode":"firstOrder","timeConstantMs":1,"ratePerSecond":2}""", 1, false)]
        [InlineData("""{"kind":"lag","id":"l","input":"u","output":"y","mode":"firstOrder","timeConstantMs":1,"min":1,"max":0}""", 1, false)]
        [InlineData("""{"kind":"profidrive","id":"p","stw1":"s","zsw1":"z","rampMs":0}""", 1, false)]
        public void Model_validation_agrees_between_the_worker_and_domain(string components, int cycleMs, bool accepted)
        {
            string json = """{"instance":"P","steps":[{"cycles":1}],"plantModel":{"cycleMs":""" + cycleMs + ",\"components\":[" + components + "]}}";
            var dto = DomainValidation.Contract<PlcSimScenario>().Read(json, "scenario");
            Assert.Equal(accepted, dto.IsValid);
            if (accepted) Assert.NotNull(PlcSimAdvancedLogic.ParseScenario(json).PlantModel);
            else Assert.Equal("plantModel",
                Assert.Throws<PlcSimAdvancedLogic.InvalidScenarioFieldException>(() => PlcSimAdvancedLogic.ParseScenario(json)).Field);
        }

        [Theory, InlineData("c", "jammed", "default", "plantModel"), InlineData("unknown", "none", "singleStep", "steps")]
        [InlineData("c", "frozen", "singleStep", "steps")]
        public void Model_and_fault_semantic_errors_identify_the_scenario_field(string id, string fault, string mode, string field)
        {
            string json = $$"""
                {"instance":"P","mode":"{{mode}}","plantModel":{"cycleMs":1,"components":[
                {"kind":"cylinder","id":"c","extend":"a","retractedSensor":"b","travelMs":1}]},
                "steps":[{"fault":{"component":"{{id}}","mode":"{{fault}}"} }]}
                """;
            var error = DomainValidation.Contract<PlcSimScenario>().Read(json, "scenario").Error!;
            var details = V4Json.Data(error)!.Value;
            Assert.Equal("INVALID_ARGUMENT", details.GetProperty("code").GetString());
            Assert.Equal("/scenario/" + field, details.GetProperty("details").GetProperty("parameter").GetString());
        }

        [Theory]
        [InlineData("singleStep", """{"cycles":100000}""", true)]
        [InlineData("singleStep", """{"waitUntil":{"A":true},"maxCycles":1}""", true)]
        [InlineData("default", """{"waitUntil":{"A":true},"timeoutMs":60000,"pollMs":5000}""", true)]
        [InlineData("default", """{"waitUntil":{"A":true},"pollMs":9}""", false)]
        [InlineData("default", """{"waitUntil":{"A":true},"timeoutMs":60001}""", false)]
        [InlineData("singleStep", """{"waitUntil":{"A":true},"timeoutMs":1}""", false)]
        public void Scenario_dto_and_parser_agree_on_mode_limits(string mode, string step, bool accepted)
        {
            string json = "{\"instance\":\"P\",\"mode\":\"" + mode + "\",\"steps\":[" + step + "]}";
            Assert.Equal(accepted, Record.Exception(() => PlcSimAdvancedLogic.ParseScenario(json)) == null);
            var result = DomainValidation.Contract<PlcSimScenario>().Read(json, "scenario");
            Assert.Equal(accepted, result.IsValid);
            if (accepted) Assert.Equal(json, V4Json.Serialize(result.Value));
        }

        [Theory]
        [MemberData(nameof(BlockEditSamples))]
        public void Block_edit_samples_keep_parser_and_domain_validation_equivalent(string family, string source, string json, bool accepted)
        {
            Assert.Equal("BlockEdit", family);
            string hash = PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(PlcDocumentEditing.Parse(Xml)));
            var legacyError = Record.Exception(() => PlcDocumentEditing.Patch(Xml, json, hash));
            var domainError = Record.Exception(() => DomainValidation.BlockEdits(DomainValidation.Read<BlockEdit[]>(json), Xml, hash));
            Assert.True(accepted == (legacyError == null), source);
            Assert.True(accepted == (domainError == null), source);
            if (accepted) Assert.Equal(PlcDocumentEditing.Patch(Xml, json, hash),
                DomainValidation.BlockEdits(DomainValidation.Read<BlockEdit[]>(json), Xml, hash));
        }


        private static JsonObject LegacyOptionalObject(string json) => string.IsNullOrWhiteSpace(json)
            ? new JsonObject() : JsonNode.Parse(json) as JsonObject ?? new JsonObject();
    }
}
