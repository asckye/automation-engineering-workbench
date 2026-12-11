using System;

namespace TiaMcp.Adapters
{
    // The linked product FoundationWorkerDispatcher binds the domain facades (ARCH-4 recipe R4). This fixture dispatches through
    // its own constructor, so the facades only need their type names; the engine properties are never read, except HardwareDevice
    // (below), whose mutation-identity hook the dispatcher reads.
    public sealed class VersionControlOperations { }
    public sealed class SafetyOperations { }
    public sealed class OnlineOperations { }
    public sealed class OptionalProductOperations { }
    public sealed class EngineeringServicesOperations { }
    public sealed class LibraryOperations { }
    public sealed class HmiOperations { }
    public sealed class OptionalEngineeringOperations { }
    public sealed class ProjectSecurityOperations { }
    public sealed class ProjectLifecycleOperations { }
    public sealed class PlcReadOperations { }
    public sealed class HardwareNetworkOperations { }
    // ARCH-4D-5b: the dispatcher reads SharedFamilyMutationIdentity from the hardware device facade; the fixture member moved here
    // from the engine stand-in (SafetyLoginDispatcher.cs; class header rename).
    public sealed class HardwareDeviceOperations
    {
        internal Action<string>? SharedFamilyMutationIdentity => null;
    }

    public sealed partial class PlcFoundationEngine
    {
        internal VersionControlOperations VersionControl => throw new NotSupportedException();
        internal SafetyOperations Safety => throw new NotSupportedException();
        internal OnlineOperations Online => throw new NotSupportedException();
        internal OptionalProductOperations OptionalProducts => throw new NotSupportedException();
        internal EngineeringServicesOperations EngineeringServices => throw new NotSupportedException();
        internal LibraryOperations Libraries => throw new NotSupportedException();
        internal HmiOperations Hmi => throw new NotSupportedException();
        internal OptionalEngineeringOperations OptionalEngineering => throw new NotSupportedException();
        internal ProjectSecurityOperations ProjectSecurity => throw new NotSupportedException();
        internal ProjectLifecycleOperations ProjectLifecycle => throw new NotSupportedException();
        internal PlcReadOperations PlcRead => throw new NotSupportedException();
        internal HardwareNetworkOperations HardwareNetwork => throw new NotSupportedException();
        internal HardwareDeviceOperations HardwareDevice { get; } = new();
        // ARCH-4D-2: SafetyLoginFixture runs the linked external-source workflow through the exchange facade.
        private PlcExchangeOperations? plcExchange;
        internal PlcExchangeOperations PlcExchange => plcExchange ??= new PlcExchangeOperations(this);
        // ARCH-4D-3: the dispatcher binds CompileSoftware, CompileLegacy and ManagePlcSafety to the organisation facade, and
        // SafetyLoginFixture runs ExecutePlcOrganisation through it.
        private PlcOrganisationOperations? plcOrganisation;
        internal PlcOrganisationOperations PlcOrganisation => plcOrganisation ??= new PlcOrganisationOperations(this);
    }
    // ARCH-4D-2: stand-in port shims of the exchange facade over the engine stand-in (SafetyLoginDispatcher.cs), which the
    // organisation stand-in below shares; no behaviour of their own.
    public sealed partial class PlcExchangeOperations
    {
        private readonly PlcFoundationEngine engine;
        internal PlcExchangeOperations(PlcFoundationEngine engine) => this.engine = engine;
        private string ReleaseKey => engine.ReleaseKey;
        private (Siemens.Engineering.SW.PlcSoftware Value, Siemens.Engineering.HW.DeviceItem Context, string ExactPath, string Device, string Host)
            ReadSelection(string softwarePath) => engine.ReadSelection(softwarePath);
        private void RequireTargetOffline((Siemens.Engineering.SW.PlcSoftware Value, Siemens.Engineering.HW.DeviceItem Context, string ExactPath,
            string Device, string Host) target) => engine.RequireTargetOffline(target);
        private void RequireProjectIdentity(string expected) => engine.RequireProjectIdentity(expected);
        private static PlcFoundationEngine.FixtureProject Project() => PlcFoundationEngine.Project();
    }
    // ARCH-4D-3: stand-in port shims of the organisation facade over the engine stand-in (SafetyLoginDispatcher.cs), which the linked
    // PlcOrganisationOperations.cs and PlcOrganisationOperations.Compile.cs use; no behaviour of their own.
    public sealed partial class PlcOrganisationOperations
    {
        private readonly PlcFoundationEngine engine;
        internal PlcOrganisationOperations(PlcFoundationEngine engine) => this.engine = engine;
        private string ReleaseKey => engine.ReleaseKey;
        private Native.Safety.SafetySession session => engine.session;
        private Native.Plc.PlcOrganisationAdapter Legacy => engine.Legacy;
        private (Siemens.Engineering.SW.PlcSoftware Value, Siemens.Engineering.HW.DeviceItem Context, string ExactPath, string Device, string Host)
            ReadSelection(string softwarePath) => engine.ReadSelection(softwarePath);
        private void RequireTargetOffline((Siemens.Engineering.SW.PlcSoftware Value, Siemens.Engineering.HW.DeviceItem Context, string ExactPath,
            string Device, string Host) target) => engine.RequireTargetOffline(target);
        private static PlcFoundationEngine.FixtureProject Project() => PlcFoundationEngine.Project();
    }
}
