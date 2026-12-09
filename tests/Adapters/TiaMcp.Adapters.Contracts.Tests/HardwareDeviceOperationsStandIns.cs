using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // Stand-in port shims of the hardware device facade (ARCH-4D-5a moved HardwareDevices.cs, .Catalog.cs, HardwareModules.cs,
    // HardwareDeviceTree.cs, HardwareObjectLocation.cs, HardwareLegacyWrites.cs, .Scalars.cs, PlcDeviceAdd.cs and
    // PlcHardwareCatalog.cs into HardwareDeviceOperations; this project links HardwareModules.cs, HardwareLegacyWrites.cs and
    // .Scalars.cs). The shims answer from the engine stand-in as before, whose members they reach became internal (access only).
    // The host callback that the linked WorkerFamilyCallbacks.cs sets moved here from the engine stand-in (class header rename).
    public sealed partial class HardwareDeviceOperations
    {
        private readonly AdapterDomains domains;
        internal HardwareDeviceOperations(AdapterDomains domains) => this.domains = domains;
        public Func<string, object?>? ResolveEngineeringItem { get; set; }

        private void Check(bool allowDisconnected = false) { }
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        private static Dictionary<string, object?> HardwareStepMeta(DateTime? timestamp, bool success)
            => EngineeringSteps.HardwareStepMeta(timestamp, success);
        private Func<string, object?>? ResolveEngineeringDevice => domains.Engine.ResolveEngineeringDevice;
        internal bool HardwareProjectMissing() => domains.Engine.HardwareProjectMissing();
        internal Siemens.Engineering.HW.Device HardwareLegacyDevice(string path) => domains.Engine.HardwareLegacyDevice(path);
        internal Siemens.Engineering.HW.DeviceItem HardwareLegacyItem(string path) => domains.Engine.HardwareLegacyItem(path);
        private Siemens.Engineering.HW.HardwareObject? HardwareResolveItem(string path) => domains.Engine.HardwareResolveItem(path);
        private static bool HardwareAttributeWritable(Siemens.Engineering.EngineeringAttributeInfo info) => PlcFoundationEngine.HardwareAttributeWritable(info);
        private static string HardwareAttributeTypes(Siemens.Engineering.EngineeringAttributeInfo info) => PlcFoundationEngine.HardwareAttributeTypes(info);
        private string HardwareExceptionDetail(Exception error) => domains.Engine.HardwareExceptionDetail(error);
        private Siemens.Engineering.HW.Subnet? HardwareFindSubnet(string name) => domains.Engine.HardwareFindSubnet(name);
        private bool IsIndustrialEthernetNode(object value) => domains.Engine.IsIndustrialEthernetNode(value);
        private T HardwareRequireUtility<T>(string identifier) where T : Siemens.Engineering.HW.Utilities.HardwareUtility
            => domains.Engine.HardwareRequireUtility<T>(identifier);
    }
}
