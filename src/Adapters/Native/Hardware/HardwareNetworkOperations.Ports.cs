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
        // Still engine members until their domain steps (ARCH-4D-5a/b Hardware).
        private Func<IDisposable>? AcquireEngineeringEditAccess => domains.Engine.AcquireEngineeringEditAccess;
        private Func<bool>? EngineeringProjectMissing => domains.Engine.EngineeringProjectMissing;
        private bool HardwareProjectMissing() => domains.Engine.HardwareProjectMissing();
        private DeviceItem? HardwareResolveItem(string path) => domains.Engine.HardwareResolveItem(path);
        private HardwareObject ExactHardware(string[] devicePath, string[] itemPath) => domains.Engine.ExactHardware(devicePath, itemPath);
        private IEnumerable<Device> EnumerateAllDevices() => domains.Engine.EnumerateAllDevices();
        private static IEnumerable<PlcFoundationEngine.NetworkNodeInfo> FindNetworkNodes(DeviceItem root, string componentSeparator = "#")
            => PlcFoundationEngine.FindNetworkNodes(root, componentSeparator);
        private static bool IsIndustrialEthernetNode(object? node) => PlcFoundationEngine.IsIndustrialEthernetNode(node);
        private static string? ReadNodeAddress(object node) => PlcFoundationEngine.ReadNodeAddress(node);
        private static string? TryGetName(object? o) => PlcFoundationEngine.TryGetName(o);
        private static object? TryGetPropertyValue(object obj, params string[] propertyNames)
            => PlcFoundationEngine.TryGetPropertyValue(obj, propertyNames);
        private static bool HardwareAttributeWritable(EngineeringAttributeInfo info) => PlcFoundationEngine.HardwareAttributeWritable(info);
        private static string HardwareAttributeTypes(EngineeringAttributeInfo info) => PlcFoundationEngine.HardwareAttributeTypes(info);
    }
}
