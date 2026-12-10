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
        var configured = new PlcSessionPort(engine.DomainsForTest);
        engine.PlcOrganisation.EngineeringPlcOrganisationSession = configured;
        Assert.Same(configured, engine.DomainsForTest.PlcSession);
        Assert.Same(configured, engine.DomainsForTest.PlcSession);
    }

    [Fact]
    public void Engineering_step_set_through_the_engine_drives_the_shared_hardware_runner()
    {
        var engine = new PlcFoundationEngine("21");
        var seen = new List<string>();
        Func<string, Func<Dictionary<string, object?>, string>, HardwareAddressingReply> step = (tool, action) =>
        {
            seen.Add(tool);
            var meta = new Dictionary<string, object?>();
            return new HardwareAddressingReply { Message = action(meta), Meta = meta };
        };
        engine.DomainsForTest.Steps.EngineeringStep = step;
        Assert.Same(step, engine.DomainsForTest.Steps.EngineeringStep);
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

    // ARCH-4B-2, 4B-3, 4C-1, 4C-2, 4C-3, 4C-4, 4C-5, 4D-1, 4D-2, 4D-3, 4D-4 and 4D-5a: the same for the version-control, Safety,
    // optional-product, engineering-services, library, HMI, optional-engineering, project-security, project-lifecycle, PLC read, PLC
    // exchange, PLC organisation, hardware network and hardware device facades.
    [Theory]
    [InlineData("VersionControl")]
    [InlineData("Safety")]
    [InlineData("OptionalProducts")]
    [InlineData("EngineeringServices")]
    [InlineData("Libraries")]
    [InlineData("Hmi")]
    [InlineData("OptionalEngineering")]
    [InlineData("ProjectSecurity")]
    [InlineData("ProjectLifecycle")]
    [InlineData("PlcRead")]
    [InlineData("PlcExchange")]
    [InlineData("PlcOrganisation")]
    [InlineData("HardwareNetwork")]
    [InlineData("HardwareDevice")]
    public void Domain_facade_is_built_once_and_shared_with_the_domains(string facade)
    {
        var engine = new PlcFoundationEngine("21");
        Func<object> fromEngine = facade switch
        {
            "VersionControl" => () => engine.VersionControl,
            "Safety" => () => engine.Safety,
            "EngineeringServices" => () => engine.EngineeringServices,
            "Libraries" => () => engine.Libraries,
            "Hmi" => () => engine.Hmi,
            "OptionalEngineering" => () => engine.OptionalEngineering,
            "ProjectSecurity" => () => engine.ProjectSecurity,
            "ProjectLifecycle" => () => engine.ProjectLifecycle,
            "PlcRead" => () => engine.PlcRead,
            "PlcExchange" => () => engine.PlcExchange,
            "PlcOrganisation" => () => engine.PlcOrganisation,
            "HardwareNetwork" => () => engine.HardwareNetwork,
            "HardwareDevice" => () => engine.HardwareDevice,
            _ => () => engine.OptionalProducts
        };
        object fromDomains = facade switch
        {
            "VersionControl" => engine.DomainsForTest.VersionControl,
            "Safety" => engine.DomainsForTest.Safety,
            "EngineeringServices" => engine.DomainsForTest.EngineeringServices,
            "Libraries" => engine.DomainsForTest.Libraries,
            "Hmi" => engine.DomainsForTest.Hmi,
            "OptionalEngineering" => engine.DomainsForTest.OptionalEngineering,
            "ProjectSecurity" => engine.DomainsForTest.ProjectSecurity,
            "ProjectLifecycle" => engine.DomainsForTest.ProjectLifecycle,
            "PlcRead" => engine.DomainsForTest.PlcRead,
            "PlcExchange" => engine.DomainsForTest.PlcExchange,
            "PlcOrganisation" => engine.DomainsForTest.PlcOrganisation,
            "HardwareNetwork" => engine.DomainsForTest.HardwareNetwork,
            "HardwareDevice" => engine.DomainsForTest.HardwareDevice,
            _ => engine.DomainsForTest.OptionalProducts
        };
        Assert.NotNull(fromEngine());
        Assert.Same(fromEngine(), fromDomains);
        Assert.Same(fromEngine(), fromEngine());
    }
}
