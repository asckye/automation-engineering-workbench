using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // The services the domain classes share. The engine creates it at the end of its constructor; later steps add one
    // property per domain class (ARCH-4 plan section 1.2).
    internal sealed class AdapterDomains
    {
        internal AdapterDomains(OpennessSessionContext context, PlcFoundationEngine engine)
        {
            Context = context;
            Engine = engine;
        }

        internal OpennessSessionContext Context { get; }
        // Transitional root reference for members that have not moved out of the engine yet.
        internal PlcFoundationEngine Engine { get; }
        // Set once by the engine constructor.
        internal EngineeringSteps Steps { get; set; } = null!;
        // Domain classes, each set once by the engine constructor.
        internal VersionControlOperations VersionControl { get; set; } = null!;
        internal SafetyOperations Safety { get; set; } = null!;
        internal OnlineOperations Online { get; set; } = null!;
        internal OptionalProductOperations OptionalProducts { get; set; } = null!;
        internal EngineeringServicesOperations EngineeringServices { get; set; } = null!;
        internal LibraryOperations Libraries { get; set; } = null!;
        internal HmiOperations Hmi { get; set; } = null!;
        internal OptionalEngineeringOperations OptionalEngineering { get; set; } = null!;
        internal ProjectSecurityOperations ProjectSecurity { get; set; } = null!;
        internal ProjectLifecycleOperations ProjectLifecycle { get; set; } = null!;
        internal PlcReadOperations PlcRead { get; set; } = null!;
        internal PlcExchangeOperations PlcExchange { get; set; } = null!;
        internal PlcOrganisationOperations PlcOrganisation { get; set; } = null!;
        internal HardwareNetworkOperations HardwareNetwork { get; set; } = null!;
        internal HardwareDeviceOperations HardwareDevice { get; set; } = null!;
        // A configured session wins; otherwise each read gets a fresh port over the engine.
        internal IPlcOrganisationSession PlcSession => PlcOrganisation.EngineeringPlcOrganisationSession ?? new PlcSessionPort(Engine);
    }
}
