using System;
using System.Collections.Generic;
using Siemens.Engineering.HW;

namespace TiaMcp.Adapters
{
    // Transitional forwarders to the hardware network and device members that moved out of the engine in ARCH-4D-4 and ARCH-4D-5a
    // (ARCH-4 plan section 1.2, recipe R5). Same names and signatures as the moved members; no native call. Each comment names the
    // step that removes it; the file goes with the last of them (ARCH-4D-5c).
    public sealed partial class PlcFoundationEngine
    {
        // ARCH-4D-5c: PlcSessionPort (engine.X); HardwareServices.cs until ARCH-4D-5b.
        internal IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        // ARCH-4D-5c: PlcSessionPort reads the host callback (set through domains.HardwareNetwork by WorkerFamilyCallbacks).
        internal Func<string, object?>? ResolveEngineeringSoftwareContainer => domains.HardwareNetwork.ResolveEngineeringSoftwareContainer;
        // ARCH-4D-5b: HardwareServices.cs.
        private Subnet? HardwareFindSubnet(string subnetName) => domains.HardwareNetwork.HardwareFindSubnet(subnetName);
        // ARCH-4D-5b: HardwareServices.cs.
        private Subnet HardwareExactSubnet(string subnetName) => domains.HardwareNetwork.HardwareExactSubnet(subnetName);
        // ARCH-4D-5b: HardwareAml.cs.
        private void HardwareWriteAdmission() => domains.HardwareNetwork.HardwareWriteAdmission();

        // Hardware device members that moved out of the engine in ARCH-4D-5a.
        // ARCH-4D-5c: PlcSessionPort (engine.X); HardwareAddressing.cs, HardwareAddressingSteps.cs and HardwareAml.cs until ARCH-4D-5b.
        internal bool HardwareProjectMissing() => domains.HardwareDevice.HardwareProjectMissing();
        // ARCH-4D-5b: HardwareAddressing.cs.
        private DeviceItem? HardwareLegacyItem(string deviceItemPath) => domains.HardwareDevice.HardwareLegacyItem(deviceItemPath);
        // ARCH-4D-5b: HardwareAddressingSteps.cs and HardwareAml.cs.
        private Device? HardwareLegacyDevice(string devicePath) => domains.HardwareDevice.HardwareLegacyDevice(devicePath);
        // ARCH-4D-5b: HardwareAml.cs.
        private IEnumerable<Device> EnumerateAllDevices() => domains.HardwareDevice.EnumerateAllDevices();
        // ARCH-4D-5b: HardwareAddressingSteps.cs (GetDeviceIpAddress). Forwarders rather than qualified calls: the Adapters.Contracts
        // tests link that file and stand in for these statics with instance members of the stand-in engine.
        private static IEnumerable<HardwareDeviceOperations.NetworkNodeInfo> FindNetworkNodes(DeviceItem root, string componentSeparator = "#")
            => HardwareDeviceOperations.FindNetworkNodes(root, componentSeparator);
        // ARCH-4D-5b: as above.
        private static object? TryGetPropertyValue(object obj, params string[] propertyNames)
            => HardwareDeviceOperations.TryGetPropertyValue(obj, propertyNames);
        // ARCH-4D-5b: as above.
        private static string? TryGetName(object? o) => HardwareDeviceOperations.TryGetName(o);
        // ARCH-4D-5b: as above.
        private static string? ReadNodeAddress(object node) => HardwareDeviceOperations.ReadNodeAddress(node);
        // ARCH-4D-5b: as above.
        private static bool IsIndustrialEthernetNode(object? node) => HardwareDeviceOperations.IsIndustrialEthernetNode(node);
    }
}
