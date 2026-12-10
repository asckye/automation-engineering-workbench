using System;
using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The hardware network (hardware-network F20 apart from the subnet and communication-connection rows, and the user-group row of
    // hardware-devices F18). Port shims: the moved bodies keep the engine member names they used (ARCH-4 plan section 1.2, recipe
    // R2). No native call here.
    public sealed partial class HardwareNetworkOperations
    {
        private readonly AdapterDomains domains;
        internal HardwareNetworkOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        private EngineeringProject? project => domains.Context.Project;
        private TiaPortal Portal() => domains.Context.RequirePortal();
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        private static string ExclusiveAccessText() => PlcFoundationEngine.ExclusiveAccessText();
        // Owned by EngineeringSteps since ARCH-4B-1.
        private HardwareAddressingReply RunHardwareAddressStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject = true, bool writing = true) => domains.Steps.RunHardwareAddressStep(tool, action, requiresProject, writing);
        // Owned by EngineeringServicesOperations since ARCH-4C-1.
        private bool HasEngineeringTransaction => domains.EngineeringServices.HasEngineeringTransaction;
        // Owned by HardwareDeviceOperations since ARCH-4D-5b.
        private Func<IDisposable>? AcquireEngineeringEditAccess => domains.HardwareDevice.AcquireEngineeringEditAccess;
        private Func<bool>? EngineeringProjectMissing => domains.HardwareDevice.EngineeringProjectMissing;
        private HardwareObject ExactHardware(string[] devicePath, string[] itemPath) => domains.HardwareDevice.ExactHardware(devicePath, itemPath);
        // Owned by HardwareDeviceOperations since ARCH-4D-5a.
        private bool HardwareProjectMissing() => domains.HardwareDevice.HardwareProjectMissing();
        private DeviceItem? HardwareResolveItem(string path) => domains.HardwareDevice.HardwareResolveItem(path);
        private IEnumerable<Device> EnumerateAllDevices() => domains.HardwareDevice.EnumerateAllDevices();
        private static IEnumerable<HardwareDeviceOperations.NetworkNodeInfo> FindNetworkNodes(DeviceItem root, string componentSeparator = "#")
            => HardwareDeviceOperations.FindNetworkNodes(root, componentSeparator);
        private static bool IsIndustrialEthernetNode(object? node) => HardwareDeviceOperations.IsIndustrialEthernetNode(node);
        private static string? ReadNodeAddress(object node) => HardwareDeviceOperations.ReadNodeAddress(node);
        private static string? TryGetName(object? o) => HardwareDeviceOperations.TryGetName(o);
        private static object? TryGetPropertyValue(object obj, params string[] propertyNames)
            => HardwareDeviceOperations.TryGetPropertyValue(obj, propertyNames);
        private static bool HardwareAttributeWritable(EngineeringAttributeInfo info) => HardwareDeviceOperations.HardwareAttributeWritable(info);
        private static string HardwareAttributeTypes(EngineeringAttributeInfo info) => HardwareDeviceOperations.HardwareAttributeTypes(info);
    }
}
