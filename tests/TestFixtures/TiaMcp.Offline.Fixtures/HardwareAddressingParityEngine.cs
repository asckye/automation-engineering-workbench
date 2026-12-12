using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcpServer.ModelContextProtocol;
using TiaMcp.ToolPipeline.ModelContextProtocol;

namespace TiaMcp.Offline.Tests;

public static class HardwareAddressingParityEngine
{
    public static CallToolResult Map(string tool, string evidence, bool write)
    {
        using var correlation = InvocationJournal.UseCorrelation("hardware-parity");
        return HardwareContract.Map(tool, new ResponseMessage { Message = "fixture", Meta = JsonNode.Parse(evidence)!.AsObject() }, write, false);
    }
}
