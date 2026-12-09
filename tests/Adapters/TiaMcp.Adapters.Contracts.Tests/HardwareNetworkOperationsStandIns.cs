using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // Stand-in port shims of the hardware network facade (ARCH-4D-4 moved HardwareNetwork.cs, .MappingRules.cs, .TransferAreas.cs,
    // HardwareNetworkLegacy.cs, .Connect.cs, .Probes.cs, .Read.cs and HardwareNetworkPrimitives.cs into HardwareNetworkOperations;
    // this project links all of them except HardwareNetworkLegacy.cs and .Probes.cs). The shims answer from the engine stand-in as
    // before. The two host callbacks that the linked WorkerFamilyCallbacks.cs sets and ConnectHardwareNodes moved here from the
    // engine stand-in (class header rename).
    public sealed partial class HardwareNetworkOperations
    {
        private readonly AdapterDomains domains;
        internal HardwareNetworkOperations(AdapterDomains domains) => this.domains = domains;
        public Func<string, object?>? ResolveEngineeringSoftwareContainer { get; set; }
        public Func<Exception, string>? FormatEngineeringException { get; set; }
        private string ConnectHardwareNodes(string plcRootPath, string hmiRootPath, string subnetName)
            => throw new InvalidOperationException("Unexpected native connection after lease refusal.");

        private void Check(bool allowDisconnected = false) { }
        private string ReleaseKey => domains.Engine.ReleaseKey;
        private Siemens.Engineering.Project? project => domains.Engine.project;
        private Siemens.Engineering.TiaPortal Portal() => domains.Engine.portal!;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        private static string ExclusiveAccessText() => PlcFoundationEngine.ExclusiveAccessText();
        private HardwareAddressingReply RunHardwareAddressStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject = true, bool writing = true) => domains.Steps.RunHardwareAddressStep(tool, action, requiresProject, writing);
        private bool HasEngineeringTransaction => domains.EngineeringServices.HasEngineeringTransaction;
        private Func<IDisposable>? AcquireEngineeringEditAccess => domains.Engine.AcquireEngineeringEditAccess;
        private Func<bool>? EngineeringProjectMissing => domains.Engine.EngineeringProjectMissing;
        private bool HardwareProjectMissing() => domains.Engine.HardwareProjectMissing();
        private Siemens.Engineering.HW.HardwareObject? HardwareResolveItem(string path) => domains.Engine.HardwareResolveItem(path);
        private Siemens.Engineering.HW.HardwareObject ExactHardware(string[] devicePath, string[] itemPath)
            => domains.Engine.ExactHardware(devicePath, itemPath);
        private string HardwareExceptionDetail(Exception error) => domains.Engine.HardwareExceptionDetail(error);
        private static bool HardwareAttributeWritable(Siemens.Engineering.EngineeringAttributeInfo info) => PlcFoundationEngine.HardwareAttributeWritable(info);
        private static string HardwareAttributeTypes(Siemens.Engineering.EngineeringAttributeInfo info) => PlcFoundationEngine.HardwareAttributeTypes(info);
    }
    // Stand-ins of the production engine forwarders (PlcFoundationEngine.HardwareForwarders.cs, not linked: its other forwarders target
    // HardwareNetworkLegacy.cs, which this project stands in on the engine), for the linked HardwareServices.cs, HardwareAml.cs and the
    // PlcSessionPort stand-in.
    public sealed partial class PlcFoundationEngine
    {
        internal IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        internal Func<string, object?>? ResolveEngineeringSoftwareContainer => domains.HardwareNetwork.ResolveEngineeringSoftwareContainer;
        private Siemens.Engineering.HW.Subnet HardwareExactSubnet(string subnetName) => domains.HardwareNetwork.HardwareExactSubnet(subnetName);
        private void HardwareWriteAdmission() => domains.HardwareNetwork.HardwareWriteAdmission();
    }
}
