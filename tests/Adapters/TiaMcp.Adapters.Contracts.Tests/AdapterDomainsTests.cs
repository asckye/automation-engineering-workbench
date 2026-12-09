using System.Collections.Generic;
using TiaMcp.Adapters;
using Xunit;

namespace TiaMcp.Adapters.Contracts.Tests;

// ARCH-4B-1: the shared PLC session and step runners live outside the engine and keep the engine's former semantics.
public sealed class AdapterDomainsTests
{
    [Fact]
    public void Plc_session_is_the_configured_session_or_a_fresh_port()
    {
        var engine = new PlcFoundationEngine("21");
        var first = engine.DomainsForTest.PlcSession;
        Assert.IsType<PlcSessionPort>(first);
        Assert.NotSame(first, engine.DomainsForTest.PlcSession);
        var configured = new PlcSessionPort(engine);
        engine.EngineeringPlcOrganisationSession = configured;
        Assert.Same(configured, engine.DomainsForTest.PlcSession);
        Assert.Same(configured, engine.DomainsForTest.PlcSession);
    }

    [Fact]
    public void Engineering_step_set_through_the_engine_drives_the_shared_hardware_runner()
    {
        var engine = new PlcFoundationEngine("21");
        var seen = new List<string>();
        engine.EngineeringStep = (tool, action) =>
        {
            seen.Add(tool);
            var meta = new Dictionary<string, object?>();
            return new HardwareAddressingReply { Message = action(meta), Meta = meta };
        };
        Assert.Same(engine.EngineeringStep, engine.DomainsForTest.Steps.EngineeringStep);
        var reply = engine.DomainsForTest.Steps.RunHardwareAddressStep("Probe", _ => "body", writing: false);
        Assert.Equal(["Probe"], seen);
        Assert.Equal("body", reply.Message);
        Assert.Equal(false, reply.Meta["mayHaveChanged"]);
        Assert.Equal(false, reply.Meta["writeOutcomeUnknown"]);
    }

    // ARCH-4B-3: the engine builds the online facade once; the engine property and the shared domains hold the same instance.
    [Fact]
    public void Online_facade_is_built_once_and_shared_with_the_domains()
    {
        var engine = new PlcFoundationEngine("21");
        Assert.NotNull(engine.Online);
        Assert.Same(engine.Online, engine.DomainsForTest.Online);
        Assert.Same(engine.Online, engine.Online);
    }
}
