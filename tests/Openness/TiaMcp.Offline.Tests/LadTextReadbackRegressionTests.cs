using System;
using System.IO;
using System.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using Xunit;

namespace TiaMcp.Offline.Tests;

public sealed class LadTextReadbackRegressionTests
{
    [Fact]
    public void ExistingRendererChecksKeepEveryAssertion()
        => LadTextRendererTests.Run((passed, message) => Assert.True(passed, message));

    [Fact]
    public void Receive_branches_keep_the_shared_length_condition_and_only_gate_the_top_move()
    {
        string root = TiaMcp.Tests.Shared.TestPaths.RepositoryRoot(AppContext.BaseDirectory);
        string xml = File.ReadAllText(Path.Combine(root, "tests/Openness/TiaMcp.Offline.Tests/Fixtures/PlcRender/ReceiveBranches.xml"));
        string text = LadTextRenderer.Render(xml);
        string[] branches = text.Split('\n').Where(line => line.StartsWith("   当 [(#Length > 0)", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, branches.Length);

        var top = Assert.Single(branches, line => line.Contains("#Gate"));
        Assert.Contains("MoveBlockI(", top);
        Assert.Contains(" · #Gate] 时: MOVE ", top);
        var middle = Assert.Single(branches, line => line.Contains("MOVE 0 → #Length"));
        Assert.DoesNotContain("#Gate", middle);
        var bottom = Assert.Single(branches, line => line.Contains("Chars_TO_Strg"));
        Assert.Contains("当 [(#Length > 0)] 时: Chars_TO_Strg(", bottom);
        Assert.Contains("#Text", bottom);
        Assert.DoesNotContain("   · Contact", text);
        Assert.DoesNotContain("   · FillBlockI", text);
    }

    [Fact]
    public void Bound_enable_and_untraced_parts_do_not_acquire_an_unconditional_rail()
    {
        const string xml = """
            <SW.Blocks.FB><ObjectList><SW.Blocks.CompileUnit><AttributeList><ProgrammingLanguage>FBD</ProgrammingLanguage>
            <NetworkSource><FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5">
              <Parts>
                <Access UId="20" Scope="LocalVariable"><Symbol><Component Name="Enable"/></Symbol></Access>
                <Part UId="21" Name="FillBlockI"/><Part UId="22" Name="OtherInstruction"/>
              </Parts>
              <Wires><Wire UId="23"><IdentCon UId="20"/><NameCon UId="21" Name="en"/></Wire></Wires>
            </FlgNet></NetworkSource></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB>
            """;
        string text = LadTextRenderer.Render(xml);
        Assert.Contains("当 [#Enable] 时: FillBlockI", text);
        Assert.Contains("   · OtherInstruction\n", text);
        Assert.DoesNotContain("RAIL", text);
    }
}
