using System;
using Siemens.Engineering.HW;

namespace TiaMcp.Adapters
{
    // Transitional forwarders to the hardware network and device members that moved out of the engine in ARCH-4D-4, ARCH-4D-5a and
    // ARCH-4D-5b (ARCH-4 plan section 1.2, recipe R5). Same names and signatures as the moved members; no native call. ARCH-4D-5c
    // deletes this file once every caller reaches the owner.
    public sealed partial class PlcFoundationEngine
    {
        // ARCH-4D-5c: PlcSessionPort (engine.X).
        internal IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        // ARCH-4D-5c: PlcSessionPort reads the host callback (set through domains.HardwareNetwork by WorkerFamilyCallbacks).
        internal Func<string, object?>? ResolveEngineeringSoftwareContainer => domains.HardwareNetwork.ResolveEngineeringSoftwareContainer;

        // Hardware device members that moved out of the engine in ARCH-4D-5a and ARCH-4D-5b.
        // ARCH-4D-5c: PlcSessionPort (engine.X).
        internal bool HardwareProjectMissing() => domains.HardwareDevice.HardwareProjectMissing();
        // ARCH-4D-5c: PlcSessionPort (engine.X).
        internal HardwareObject ExactHardware(string[] devicePath, string[] itemPath) => domains.HardwareDevice.ExactHardware(devicePath, itemPath);
        // ARCH-4D-5c: the per-request PutGetAccess reads the host callback (set through domains.HardwareDevice by WorkerFamilyCallbacks).
        internal Func<string, object?>? ResolveEngineeringDevice => domains.HardwareDevice.ResolveEngineeringDevice;
    }
}
