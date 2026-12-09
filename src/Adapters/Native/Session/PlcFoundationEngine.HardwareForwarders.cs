using System;
using System.Collections.Generic;
using Siemens.Engineering.HW;

namespace TiaMcp.Adapters
{
    // Transitional forwarders to the hardware network members that moved out of the engine in ARCH-4D-4 (ARCH-4 plan section 1.2,
    // recipe R5). Same names and signatures as the moved members; no native call. Each comment names the step that removes it; the
    // file goes with the last of them (ARCH-4D-5c).
    public sealed partial class PlcFoundationEngine
    {
        // ARCH-4D-5c: PlcSessionPort (engine.X); HardwareServices.cs until ARCH-4D-5b.
        internal IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        // ARCH-4D-5c: PlcSessionPort reads the host callback (set through domains.HardwareNetwork by WorkerFamilyCallbacks).
        internal Func<string, object?>? ResolveEngineeringSoftwareContainer => domains.HardwareNetwork.ResolveEngineeringSoftwareContainer;
        // ARCH-4D-5a: HardwareLegacyWrites.cs and HardwareLegacyWrites.Scalars.cs.
        private string HardwareExceptionDetail(Exception error) => domains.HardwareNetwork.HardwareExceptionDetail(error);
        // ARCH-4D-5b: HardwareLegacyWrites.cs (ARCH-4D-5a) and HardwareServices.cs.
        private Subnet? HardwareFindSubnet(string subnetName) => domains.HardwareNetwork.HardwareFindSubnet(subnetName);
        // ARCH-4D-5a: HardwareLegacyWrites.cs.
        private List<object?> HardwareBuildSubnetReadbackJson(string subnetName) => domains.HardwareNetwork.HardwareBuildSubnetReadbackJson(subnetName);
        // ARCH-4D-5a: HardwareLegacyWrites.cs (a forwarder rather than a qualified call: the Adapters.Contracts stand-in of this method
        // takes the stand-in engine's own private NetworkNodeInfo).
        private static string HardwareFormatNodeInfo(NetworkNodeInfo info) => HardwareNetworkOperations.HardwareFormatNodeInfo(info);
        // ARCH-4D-5a: as above.
        private static List<object?> HardwareLineArray(IEnumerable<string> lines) => HardwareNetworkOperations.HardwareLineArray(lines);
        // ARCH-4D-5b: HardwareServices.cs.
        private Subnet HardwareExactSubnet(string subnetName) => domains.HardwareNetwork.HardwareExactSubnet(subnetName);
        // ARCH-4D-5a: HardwareDevices.cs.
        private object? HardwareGetDeviceItemNetworkInfo(string deviceItemPath) => domains.HardwareNetwork.HardwareGetDeviceItemNetworkInfo(deviceItemPath);
        // ARCH-4D-5b: HardwareAml.cs.
        private void HardwareWriteAdmission() => domains.HardwareNetwork.HardwareWriteAdmission();
    }
}
