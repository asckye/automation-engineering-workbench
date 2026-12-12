using System.Linq;
using Xunit;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.Offline.Tests
{
    public sealed class SimaticSdOfflineAnalysisTests
    {
        [Fact]
        public void Standalone_TYPE_introduces_the_UDT_name_and_structure_on_the_next_line()
        {
            var doc = OfflineAnalysisLogic.ParseText("""
                TYPE
                    UDT_B2_Point : STRUCT
                        { S7_MLC := "MLC_485" }
                        X : Real;
                        { S7_MLC := "MLC_4Rx" }
                        Y : Real;
                        { S7_MLC := "MLC_46R" }
                        Valid : Bool;
                    END_STRUCT;
                END_TYPE
                """, "UDT_B2_Point.s7dcl");
            Assert.Empty(doc.Warnings);
            Assert.Equal("UDT_B2_Point", doc.BlockName);
            Assert.Equal("PlcStruct", doc.BlockType);
            Assert.Equal(new[] { "X", "Y", "Valid" }, doc.Members.Select(m => m.Path));
            Assert.All(doc.Members, member => Assert.Equal("None", member.Section));
        }
    }
}
