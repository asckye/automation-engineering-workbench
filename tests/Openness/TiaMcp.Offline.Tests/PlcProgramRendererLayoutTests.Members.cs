using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed partial class PlcProgramRendererLayoutTests
    {
        private const string MemberPaths = Fixtures + "ConveyorN5N6.xml";

        [Fact]
        public void Quoted_dots_and_array_indices_belong_to_their_member()
        {
            var tag = XElement.Parse("""
                <Access Scope="GlobalVariable" UId="1">
                  <Symbol>
                    <Component Name="Line.01"/>
                    <Component Name="Conveyor_BUFFER">
                      <Access Scope="LiteralConstant"><Constant><ConstantType>DInt</ConstantType><ConstantValue>12</ConstantValue></Constant></Access>
                    </Component>
                    <Component Name="Station.B"/>
                    <Component Name="VeryLong_UnbrokenMemberName"/>
                  </Symbol>
                </Access>
                """);
            var operand = XElement.Parse("<Wire><IdentCon UId='1'/><NameCon UId='2' Name='operand'/></Wire>");
            var svg = Draw(Network(new[] { tag, Part(2, "Contact"), Part(3, "Coil") },
                Wire("rail", "2.in"), Wire("2.out", "3.in"), operand));
            Assert.Equal(new[] { "\"Line.01\"", ".Conveyor_BUFFER[12]", ".\"Station.B\"", ".VeryLong_UnbrokenMemberName" },
                Lines(Assert.Single(Kind(svg, "operand"))));
            AssertLabels(svg, "quoted global operand");
        }

        [Fact]
        public void Moving_a_leading_dot_does_not_add_a_line_to_a_full_pin_operand()
        {
            var pins = Kind(DrawCallRows(false), "pin-value").ToArray();
            Assert.Equal(new[] { "\"DB_EventHistory\"", ".Stations[2]", ".LatestMessage.Code" },
                Lines(Assert.Single(pins, p => p.Value == "\"DB_EventHistory\".Stations[2].LatestMessage.Code")));
            Assert.Equal(new[] { "\"DB_Interlocks\"", ".Zone[5].BufferFull" },
                Lines(Assert.Single(pins, p => p.Value == "\"DB_Interlocks\".Zone[5].BufferFull")));
        }

        [Fact]
        public void A_short_DB_path_fits_on_one_line()
        {
            var tag = XElement.Parse("<Access Scope='GlobalVariable' UId='1'><Symbol><Component Name='DB'/><Component Name='Run'/></Symbol></Access>");
            var operand = XElement.Parse("<Wire><IdentCon UId='1'/><NameCon UId='2' Name='operand'/></Wire>");
            var svg = Draw(Network(new[] { tag, Part(2, "Coil") }, Wire("rail", "2.in"), operand));
            Assert.Equal(new[] { "\"DB\".Run" }, Lines(Assert.Single(Kind(svg, "operand"))));
        }

        [Fact]
        public void Long_DB_paths_pair_adjacent_members_from_the_leaf_when_they_fit()
        {
            var networks = Page(MemberPaths);
            string[] Rows(int network, string tag) => Lines(Assert.Single(networks[network].Descendants(),
                element => element.Name.LocalName == "text" && element.Value == tag));

            Assert.Equal(new[] { "\"ConveyorData\"", ".Status.MotorRunning" }, Rows(0, "\"ConveyorData\".Status.MotorRunning"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".ManualControl", ".Status.JogPermitted" },
                Rows(1, "\"ConveyorData\".ManualControl.Status.JogPermitted"));
            Assert.Equal(new[] { "\"ConveyorTimers\"", ".InfeedStable.Q" }, Rows(1, "\"ConveyorTimers\".InfeedStable.Q"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".Buffer.ReleaseEnabled" }, Rows(1, "\"ConveyorData\".Buffer.ReleaseEnabled"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".Interlock", ".StartPermitted" }, Rows(0, "\"ConveyorData\".Interlock.StartPermitted"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".Timing", ".InfeedFilterTime" }, Rows(0, "\"ConveyorData\".Timing.InfeedFilterTime"));
            Assert.Equal(new[] { "\"ConveyorData\"", ".EdgeMemory", ".PreviousRunningForRise" },
                Rows(0, "\"ConveyorData\".EdgeMemory.PreviousRunningForRise"));
        }

        [Fact]
        public void Conveyor_labels_keep_each_long_member_whole_in_both_renderers()
        {
            var page = Page(MemberPaths);
            var atlas = Atlas(MemberPaths);
            Assert.Equal(2, page.Length);
            Assert.Equal(page.Length, atlas.Length);
            for (int i = 0; i < page.Length; i++)
            {
                var svg = page[i];
                Assert.True(XNode.DeepEquals(svg, atlas[i]));
                var operands = Kind(svg, "operand").Concat(Kind(svg, "pin-value"))
                    .Concat(Kind(svg, "instance")).Concat(Kind(svg, "edge-memory")).ToArray();
                Assert.Equal(i == 0 ? 15 : 12, operands.Length);
                foreach (var label in operands)
                {
                    var rows = Lines(label);
                    Assert.Equal(label.Value.Split('.')[0], rows[0]);
                    Assert.All(rows.Skip(1), row =>
                    {
                        Assert.StartsWith(".", row);
                        Assert.InRange(row.Count(c => c == '.'), 1, 2);
                        Assert.DoesNotContain("..", row);
                        Assert.False(row.EndsWith(".", System.StringComparison.Ordinal));
                    });
                }
                Assert.Equal(i == 0 ? "\"ConveyorData\".EdgeMemory.PreviousRunningForRise"
                    : "\"ConveyorData\".EdgeMemory.PreviousRunningForFall", Kind(svg, "edge-memory").Single().Value);
                string[] expectedConnections = i == 0
                    ? new[] { "10.in|left rail", "10.out|11.in|17.in", "11.out|12.in|16.in", "12.out|13.in|14.in",
                        "13.out|19.in", "14.out|15.in", "15.out|16.out|18.out|19.q|21.in", "17.out|18.in", "21.out|22.in", "22.out|right rail" }
                    : new[] { "10.in|left rail", "10.out|11.in|13.in", "11.out|12.in", "12.out|14.out|17.out|18.out|21.in",
                        "13.out|14.in|15.in", "15.out|16.in|18.in", "16.out|17.in", "21.out|22.in", "22.out|right rail" };
                Assert.Equal(expectedConnections, Connections(svg, MemberPaths));
                AssertLabels(svg, MemberPaths);
                AssertClear(svg, MemberPaths);
            }
        }

        private static XElement Member(string name, string index = "") => new("Component", new XAttribute("Name", name), index.Length == 0 ? null
            : new XElement("Access", new XAttribute("Scope", "LiteralConstant"),
                new XElement("Constant", new XElement("ConstantType", "DInt"), new XElement("ConstantValue", index))));
        private static XElement Tag(int id, params XElement[] members) => new("Access", new XAttribute("UId", id),
            new XAttribute("Scope", "GlobalVariable"), new XElement("Symbol", members.Cast<object>()));
        private static XElement Note(XElement part, string comment)
        {
            part.Add(new XElement("Comment", new XElement("Text", comment)));
            return part;
        }

        // The same tag at a coil (22 characters) and at an input of a call (18 characters), each drawn clear of its neighbours.
        private static (string[] symbol, string[] pin) OperandRows(string where, params XElement[] members)
        {
            var svg = Draw(Network(new[] { Tag(50, members), Tag(51, members), Part(1, "Contact"), Block(2, 2, 0), Part(3, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.en"), Wire("2.eno", "3.in"), Operand(50, 3, "operand"), Operand(51, 2, "I1")));
            AssertClear(svg, where);
            AssertLabels(svg, where, "2");
            return (Lines(Assert.Single(Kind(svg, "operand"))), Lines(Assert.Single(Kind(svg, "pin-value"))));
        }

        [Fact]
        public void Comments_keep_their_line_width_when_they_look_like_a_DB_path()
        {
            const string note = "\"电机\"启动条件：所有安全门关闭且急停复位并且气压正常.延时三秒后允许本站自动运行";
            const string plain = "（电机）启动条件：所有安全门关闭且急停复位并且气压正常，延时三秒后允许本站自动运行";
            XElement Circuit(string text) => Draw(Network(new[] { Note(Part(1, "Contact"), text), Note(Part(2, "Move"), text), Part(3, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.en"), Wire("2.eno", "3.in")));
            var svg = Circuit(note);
            var comments = Kind(svg, "symbol-comment").ToArray();
            Assert.Equal(2, comments.Length);
            foreach (var comment in comments)
            {
                Assert.Equal(note, string.Concat(Lines(comment)));
                Assert.All(Lines(comment), line => Assert.InRange(line.Length, 1, 24));
            }
            Assert.True(Rails(svg).right <= Rails(Circuit(plain)).right);
            AssertClear(svg, "comment");
            AssertLabels(svg, "comment");
        }

        [Fact]
        public void A_member_too_long_for_any_label_is_split_without_losing_text()
        {
            const string path = "\"DB_Line\".AutomaticSequenceStepEnableConditionForTransferUnit";
            var (symbol, pin) = OperandRows("long member", Member("DB_Line"), Member("AutomaticSequenceStepEnableConditionForTransferUnit"));
            foreach (var (rows, width) in new[] { (symbol, 22), (pin, 19) })
            {
                Assert.Equal(path, string.Concat(rows));
                Assert.Equal("\"DB_Line\"", rows[0]);
                Assert.StartsWith(".Automatic", rows[1]);
                Assert.All(rows, row => Assert.InRange(row.Length, 1, width));
            }
        }

        [Theory]
        [InlineData(27, 2)]
        [InlineData(28, 3)]
        public void A_member_is_split_only_above_the_width_limit(int length, int rows)
        {
            // With its separator the first name is as long as .VeryLong_UnbrokenMemberName (28 characters), the second one character longer.
            string name = new string('A', length);
            var (symbol, pin) = OperandRows("limit " + length, Member("DB_Line"), Member(name));
            Assert.Equal(rows, symbol.Length);
            Assert.Equal(rows, pin.Length);
            Assert.Equal("\"DB_Line\"." + name, string.Concat(symbol));
            Assert.Equal("\"DB_Line\"." + name, string.Concat(pin));
        }

        [Fact]
        public void Short_members_share_a_line_from_the_leaf_while_they_fit()
        {
            var (symbol, pin) = OperandRows("short members",
                Member("L"), Member("St", "1"), Member("Ax", "2"), Member("Ctl"), Member("Sts"), Member("Run"));
            Assert.Equal(new[] { "\"L\"", ".St[1]", ".Ax[2].Ctl.Sts.Run" }, symbol);
            Assert.Equal(symbol, pin);
        }

        [Fact]
        public void Wrapped_operands_keep_their_whole_text()
        {
            var samples = new (string text, XElement[] members)[]
            {
                ("\"Line.01.A\".\"Station.B\".\"Axis.Z.StatusWordOfTheSecondConveyorDrive\".Run",
                    new[] { Member("Line.01.A"), Member("Station.B"), Member("Axis.Z.StatusWordOfTheSecondConveyorDrive"), Member("Run") }),
                ("\"DB_Recipe\".Steps[12].Parameters[3].RequestedTemperatureOfTheHeatingZone[4].Actual", new[] { Member("DB_Recipe"),
                    Member("Steps", "12"), Member("Parameters", "3"), Member("RequestedTemperatureOfTheHeatingZone", "4"), Member("Actual") }),
                ("\"Line data\".\"Motor status of the second conveyor\".\"Is running\"",
                    new[] { Member("Line data"), Member("Motor status of the second conveyor"), Member("Is running") }),
                ("\"输送线数据\".二号缓存位空闲并收到下游接收许可后允许本批物料转入.允许启动",
                    new[] { Member("输送线数据"), Member("二号缓存位空闲并收到下游接收许可后允许本批物料转入"), Member("允许启动") }),
                ("\"GlobalDataBlockOfTheWholeProductionLineNorth\".Run", new[] { Member("GlobalDataBlockOfTheWholeProductionLineNorth"), Member("Run") })
            };
            foreach (var (text, members) in samples)
            {
                var (symbol, pin) = OperandRows(text, members);
                foreach (var (rows, width) in new[] { (symbol, 22), (pin, 19) })
                {
                    Assert.Equal(text, string.Concat(rows));
                    Assert.DoesNotContain(".", rows);
                    // Only a member of at most 200 units may be longer than the line width.
                    Assert.All(rows, row => Assert.True(row.Length <= width || row.Sum(c => c <= 255 ? 7 : 14) <= 200, row));
                }
            }
        }

        [Fact]
        public void An_absolute_address_stays_on_one_line()
        {
            XElement Address(int id) => new("Access", new XAttribute("UId", id), new XAttribute("Scope", "Address"), new XElement("Address",
                new XAttribute("Area", "Memory"), new XAttribute("Type", "Bool"), new XAttribute("BitOffset", 12345)));
            var svg = Draw(Network(new[] { Address(50), Address(51), Part(1, "Contact"), Block(2, 1, 0), Part(3, "Coil") },
                Wire("rail", "1.in"), Wire("1.out", "2.en"), Wire("2.eno", "3.in"), Operand(50, 3, "operand"), Operand(51, 2, "I1")));
            Assert.Equal(new[] { "%M1543.1" }, Lines(Assert.Single(Kind(svg, "operand"))));
            Assert.Equal(new[] { "%M1543.1" }, Lines(Assert.Single(Kind(svg, "pin-value"))));
            AssertLabels(svg, "address");
        }
    }
}
