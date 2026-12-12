using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Contracts.Models.Errors;
using TiaOpenness.Contracts.Models.Policies;
using TiaOpenness.Contracts.Rpc;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class PortalProcessConnectionTests
{
    private static PortalProcessInfo[] Processes() =>
    [
        new() { ProcessId = 123, ProjectPath = @"D:\项目\Line.ap21", Release = "21.0", UiMode = "WithUserInterface" },
        new() { ProcessId = 456, ProjectPath = null, Release = "21.0", UiMode = "WithoutUserInterface" },
    ];

    [Fact]
    public void Explicit_PID_selects_exactly_and_never_probes_other_processes()
    {
        var processes = Processes();
        Assert.Same(processes[1], PortalProcessSelection.Select(processes, 456, "21.0", _ => throw new Exception("Unexpected OS probe")));
    }

    [Theory]
    [InlineData(false, "has exited")]
    [InlineData(true, "another release")]
    public void Missing_PID_refuses_with_the_reason_instead_of_selecting_another(bool running, string reason)
    {
        var error = Assert.Throws<InvalidOperationException>(() => PortalProcessSelection.Select(Processes(), 789, "21.0", pid =>
        { Assert.Equal(789, pid); return running; }));
        Assert.Contains(reason, error.Message);
        Assert.Contains("789", error.Message);
    }

    [Fact]
    public void Omitted_PID_keeps_zero_one_and_several_process_behaviour()
    {
        var processes = Processes();
        Assert.Null(PortalProcessSelection.Select([], null, "21.0", _ => throw new Exception()));
        Assert.Same(processes[0], PortalProcessSelection.Select([processes[0]], null, "21.0", _ => throw new Exception()));
        var error = Assert.Throws<PortalProcessSelectionRequiredException>(() => PortalProcessSelection.Select(processes, null, "21.0", _ => throw new Exception()));
        Assert.Same(processes, error.Processes);
        Assert.Contains(processes[0].ProjectPath, error.Message);
        Assert.Contains("PID 456: no project", error.Message);
    }

    [Fact]
    public void Process_snapshot_round_trips_and_captures_its_bridge_golden_when_requested()
    {
        var process = Processes()[0];
        var wire = BridgeJson.Serialize(process);
        Assert.Equal(wire, BridgeJson.Serialize(BridgeJson.Deserialize<PortalProcessInfo>(wire)));
        if (System.Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") != "1") return;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AGENTS.md"))) root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root.FullName, "tests/Workbench/TiaOpenness.Core.Tests/BridgeJsonGolden.json");
        var source = File.ReadAllText(path);
        var golden = JsonNode.Parse(source).AsObject();
        if (golden.ContainsKey(nameof(PortalProcessInfo)))
        {
            Assert.Equal(wire, BridgeJson.Serialize(BridgeJson.Deserialize<PortalProcessInfo>(golden[nameof(PortalProcessInfo)].ToJsonString())));
            Assert.Fail("Golden regeneration was requested. PortalProcessInfo already matches the bridge golden. "
                + "Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
        }
        int end = source.LastIndexOf('}');
        var updated = source[..end].TrimEnd() + ",\n  \"PortalProcessInfo\": " + wire + "\n}\n";
        File.WriteAllText(path, updated.Replace("\r\n", "\n"), new UTF8Encoding(false));
        Assert.Fail("Bridge goldens were regenerated. Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
    }
}
