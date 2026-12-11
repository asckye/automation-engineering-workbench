using System;
using System.Linq;
using System.Reflection;

// Shape checks for the 2.7.19 families: PLCSIM Advanced channel (late-bound; the API is not on the
// build machine, so the tool-level safety defaults and the reflection member names are checked),
// offline documentation/lint tools and the AML builder (pure file tools, taxonomy tags + defaults).
internal static class SimulationDocumentationShapeChecks
{
    internal static void Run(Assembly server, Action<bool, string> check)
    {
        var channel = Program.FindServerType(server, "TiaMcp.OnlineChannels.Runtime.PlcSimAdvancedChannel");
        foreach (var member in new[] { "Load", "ProbePaths", "RegisteredInstances", "OpenInterface", "Register", "Lifecycle", "SetOperatingMode", "RunToNextSyncPoint", "UpdateTagList", "Tags", "Read", "Write", "Dispose" })
            check(channel.GetMethod(member) != null, "PlcSimAdvancedChannel." + member);
        var logic = Program.FindServerType(server, "TiaMcp.Logic.Runtime.PlcSimAdvancedLogic");
        check((string?)logic.GetField("ApiFileName")?.GetRawConstantValue() == "Siemens.Simatic.Simulation.Runtime.Api.x64.dll", "API file name is the official x64 assembly");
        check(server.GetReferencedAssemblies().All(a => !a.Name.StartsWith("Siemens.Simatic.Simulation", StringComparison.OrdinalIgnoreCase)), "server does not reference the PLCSIM Advanced assembly at compile time (late binding only)");

        var docLogic = Program.FindServerType(server, "TiaMcp.Logic.ModelContextProtocol.PlcDocumentationLogic");
        check(docLogic.GetMethod("RuleCatalog") != null && docLogic.GetMethod("ParseFlgNet") != null && docLogic.GetMethod("Mermaid") != null, "PlcDocumentationLogic rendering/lint entry points");
        check(Program.FindServerType(server, "TiaMcp.Logic.Siemens.HardwareAmlLogic").GetMethod("BuiltinSkeleton") != null, "HardwareAmlLogic.BuiltinSkeleton");
    }
}
