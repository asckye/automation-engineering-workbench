using TiaMcp.Adapters.Contracts;
using Xunit;

public sealed class RuntimeOnlineTargetPolicyTests
{
    [Theory]
    [InlineData("TraceTagCauseLive", "s7", "ip")]
    [InlineData("TraceTagCauseLive", null, "ip")]
    [InlineData("TraceTagCauseLive", "", "ip")]
    [InlineData("TraceTagCauseLive", "plcsimAdvanced", null)]
    [InlineData("GetPlcLiveValuesS7", "plcsimAdvanced", "ip")]
    [InlineData("GetPlcWebVars", "plcsimAdvanced", "host")]
    public void Trace_live_address_parameter_follows_the_channel(string tool, string? channel, string? address)
        => Assert.Equal(address, OnlineTargetPolicy.AddressParameter(tool, channel));

    [Theory]
    [InlineData(null, "192.0.2.10", "", "CPU", null)]
    [InlineData("s7", "", "", "", "ip")]
    [InlineData("s7", "192.0.2.10", "MCP_SIM", "", "instanceName")]
    [InlineData("plcsimAdvanced", "", "", "", "instanceName")]
    [InlineData("plcsimAdvanced", "", " ", "", "instanceName")]
    [InlineData("plcsimAdvanced", "", "bad/name", "", "instanceName")]
    [InlineData("plcsimAdvanced", "192.0.2.10", "MCP_SIM", "", "ip")]
    [InlineData("plcsimAdvanced", "", "MCP_SIM", "CPU", "expectModuleContains")]
    [InlineData("plcsimAdvanced", "", "MCP_SIM", "", null)]
    public void Trace_live_channel_input_problems(string? channel, string ip, string instance, string module, string? expected)
    {
        string Text(string name) => name switch { "ip" => ip, "instanceName" => instance, "expectModuleContains" => module, _ => throw new Exception(name) };
        Assert.Equal(expected, OnlineTargetPolicy.ChannelInputProblem("TraceTagCauseLive", channel, Text));
        Assert.Null(OnlineTargetPolicy.ChannelInputProblem("MonitorPlcWatchTableS7", channel, Text));
    }

    [Theory]
    [InlineData("GetPlcLiveValuesS7", "ip")]
    [InlineData("SamplePlcLiveValuesS7", "ip")]
    [InlineData("MonitorPlcWatchTableS7", "ip")]
    [InlineData("TraceTagCauseLive", "ip")]
    [InlineData("ProbeS7CpuIdentity", "ip")]
    [InlineData("GetPlcRunStateS7", "ip")]
    [InlineData("GetPlcWebVars", "host")]
    [InlineData("GetPlcWebDiagnostics", "host")]
    [InlineData("WritePlcWebVars", "host")]
    [InlineData("SetPlcWebOperatingMode", "host")]
    [InlineData("GetPlcLiveValuesOpcUa", "endpointUrl")]
    public void Runtime_tools_share_the_list_and_preserve_unconfigured_behavior(string tool, string parameter)
    {
        Assert.Equal(parameter, OnlineTargetPolicy.AddressParameter(tool));
        string Target(string host) => parameter == "endpointUrl" ? "opc.tcp://" + host + ":4840/server" : host;
        // Online writes need an IPv4 literal even without a list; reads keep the unconfigured behaviour.
        Assert.Equal(tool is "WritePlcWebVars" or "SetPlcWebOperatingMode" ? "online-target-not-ipv4" : null,
            OnlineTargetPolicy.RuntimeRefusal(tool, Target("plc.example"), null)?.Condition);
        Assert.Null(OnlineTargetPolicy.RuntimeRefusal(tool, Target("192.168.1.10"), null));
        Assert.Null(OnlineTargetPolicy.RuntimeRefusal(tool, Target("192.168.1.10"), OnlineTargetPolicy.Parse("target=192.168.1.0/24")));
        Assert.Equal("online-target-not-allowed", OnlineTargetPolicy.RuntimeRefusal(tool, Target("10.1.2.3"),
            OnlineTargetPolicy.Parse("target=192.168.1.10"))!.Value.Condition);
        Assert.Equal("online-target-not-allowed", OnlineTargetPolicy.RuntimeRefusal(tool, Target("192.168.1.10"),
            OnlineTargetPolicy.Parse(""))!.Value.Condition);
        Assert.Equal("online-target-list-invalid", OnlineTargetPolicy.RuntimeRefusal(tool, Target("plc.example"),
            OnlineTargetList.Invalid)!.Value.Condition);
    }

    [Theory]
    [InlineData("GetPlcWebVars", "192.168.1.10:8443", true)]
    [InlineData("GetPlcWebVars", " 192.168.1.10:443 ", true)]
    [InlineData("GetPlcWebVars", "192.168.1.10:443@plc.example", false)]
    [InlineData("GetPlcWebVars", "plc.example:443", false)]
    [InlineData("GetPlcLiveValuesOpcUa", "opc.tcp://192.168.1.10:4840/path?x=y", true)]
    [InlineData("GetPlcLiveValuesOpcUa", "opc.tcp://192.168.1.10@plc.example:4840", false)]
    [InlineData("GetPlcLiveValuesOpcUa", "opc.tcp://plc.example:4840/192.168.1.10", false)]
    [InlineData("GetPlcLiveValuesOpcUa", "192.168.1.10", false)]
    public void Host_extraction_checks_the_actual_authority(string tool, string target, bool allowed)
        => Assert.Equal(allowed, OnlineTargetPolicy.RuntimeRefusal(tool, target, OnlineTargetPolicy.Parse("target=192.168.1.10")) == null);

    [Theory]
    [InlineData("WritePlcWebVars", "plc.local", "online-target-not-ipv4")]
    [InlineData("SetPlcWebOperatingMode", "plc.local:443", "online-target-not-ipv4")]
    [InlineData("WritePlcWebVars", "192.168.001.010", "online-target-not-ipv4")]
    [InlineData("WritePlcWebVars", "192.168.0.10@plc.local", "online-target-not-ipv4")]
    [InlineData("WritePlcWebVars", "192.168.0.10", null)]
    [InlineData("SetPlcWebOperatingMode", "192.168.0.10:8443", null)]
    [InlineData("GetPlcWebVars", "plc.local", null)]
    [InlineData("GetPlcWebDiagnostics", "plc.local", null)]
    public void Online_writes_without_a_list_need_an_IPv4_literal(string tool, string host, string? condition)
    {
        var refusal = OnlineTargetPolicy.RuntimeRefusal(tool, host, null);
        Assert.Equal(condition, refusal?.Condition);
        if (refusal != null) Assert.Equal("host", refusal.Value.Parameter);
        // With a list the address rule is unchanged: a listed literal passes, a hostname is outside the list.
        Assert.Null(OnlineTargetPolicy.RuntimeRefusal(tool, "192.168.0.10", OnlineTargetPolicy.Parse("target=192.168.0.10")));
        Assert.Equal("online-target-not-allowed",
            OnlineTargetPolicy.RuntimeRefusal(tool, "plc.local", OnlineTargetPolicy.Parse("target=192.168.0.10"))!.Value.Condition);
    }

    public static IEnumerable<object[]> NonLiterals =>
        from tool in new[] { "ProbeS7CpuIdentity", "GetPlcWebVars", "GetPlcLiveValuesOpcUa" }
        from host in new[] { "plc.example", "localhost", "127.1", "2130706433", "0x7f000001", "192.168.001.010", "[::1]", "", "+192.168.1.10" }
        select new object[] { tool, tool == "GetPlcLiveValuesOpcUa" ? "opc.tcp://" + host + ":4840" : host };

    [Theory, MemberData(nameof(NonLiterals))]
    public void Configured_lists_refuse_DNS_IPv6_and_ambiguous_IPv4_even_with_an_all_addresses_CIDR(string tool, string target)
    {
        Assert.Null(OnlineTargetPolicy.RuntimeRefusal(tool, target, null));
        var refusal = OnlineTargetPolicy.RuntimeRefusal(tool, target, OnlineTargetPolicy.Parse("target=0.0.0.0/0"));
        Assert.NotNull(refusal);
        Assert.Equal("online-target-not-allowed", refusal.Value.Condition);
    }

    [Theory]
    [InlineData("ManagePlcSimAdvancedInstance")]
    [InlineData("WritePlcSimAdvancedTags")]
    [InlineData("RunPlcSimAdvancedTestScenario")]
    [InlineData("GetUnifiedRuntimeTags")]
    [InlineData("UnifiedOpenPipeRequest")]
    public void Non_address_channels_are_excluded(string tool)
        => Assert.Null(OnlineTargetPolicy.RuntimeRefusal(tool, "", OnlineTargetList.Invalid));
}
