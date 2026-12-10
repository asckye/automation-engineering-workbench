using System;
using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.SW;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Contracts.Candidates;
using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // Hardware devices, modules, the catalog, the legacy device writes, the device services, addressing and AML (hardware-devices F18
    // apart from the user-group row, the F20 subnet and communication-connection rows, hardware-addressing F19, hardware-aml F21, root
    // SearchHardwareCatalog and AddDeviceWithFallback). Port shims: the moved bodies keep the engine member names they used (ARCH-4
    // plan section 1.2, recipe R2). No native call here.
    public sealed partial class HardwareDeviceOperations
    {
        private readonly AdapterDomains domains;
        internal HardwareDeviceOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        private EngineeringProject? project => domains.Context.Project;
        private TiaPortal? portal => domains.Context.Portal;
        private TiaPortal Portal() => domains.Context.RequirePortal();
        private EngineeringProject Project() => domains.Context.RequireProject();
        private IPlcBindingView lifecycle => domains.Context.Binding;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Owned by EngineeringSteps since ARCH-4B-1.
        private static Dictionary<string, object?> HardwareStepMeta(DateTime? timestamp, bool success)
            => EngineeringSteps.HardwareStepMeta(timestamp, success);
        // Owned by HardwareNetworkOperations since ARCH-4D-4.
        private string HardwareExceptionDetail(Exception error) => domains.HardwareNetwork.HardwareExceptionDetail(error);
        private Subnet? HardwareFindSubnet(string subnetName) => domains.HardwareNetwork.HardwareFindSubnet(subnetName);
        private List<object?> HardwareBuildSubnetReadbackJson(string subnetName) => domains.HardwareNetwork.HardwareBuildSubnetReadbackJson(subnetName);
        private object? HardwareGetDeviceItemNetworkInfo(string deviceItemPath) => domains.HardwareNetwork.HardwareGetDeviceItemNetworkInfo(deviceItemPath);
        private static string HardwareFormatNodeInfo(NetworkNodeInfo info) => HardwareNetworkOperations.HardwareFormatNodeInfo(info);
        private static List<object?> HardwareLineArray(IEnumerable<string> lines) => HardwareNetworkOperations.HardwareLineArray(lines);
        // Session-owner members that stay in the engine (catalog binding, device-creation binding, project identity).
        private void RequireHardwareCatalogBinding() => domains.Engine.RequireHardwareCatalogBinding();
        private bool WorkerSessionBindingConfigured => domains.Engine.WorkerSessionBindingConfigured;
        private CandidateIdentity DeviceCreationBindingIdentity(Func<string> path) => domains.Engine.DeviceCreationBindingIdentity(path);
        private void RequireProjectIdentity(string expectedProjectFile) => domains.Engine.RequireProjectIdentity(expectedProjectFile);
        private static string ExclusiveAccessText() => PlcFoundationEngine.ExclusiveAccessText();
        // Owned by EngineeringSteps since ARCH-4B-1 (the services, addressing and AML facades moved here in ARCH-4D-5b).
        private HardwareAddressingReply RunHardwareAddressStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject = true, bool writing = true) => domains.Steps.RunHardwareAddressStep(tool, action, requiresProject, writing);
        // Owned by PlcReadOperations since ARCH-4D-1.
        private PlcReadCandidate<PlcSoftware> ReadSelection(string softwarePath) => domains.PlcRead.ReadSelection(softwarePath);
        // Owned by HardwareNetworkOperations since ARCH-4D-4.
        private Subnet HardwareExactSubnet(string subnetName) => domains.HardwareNetwork.HardwareExactSubnet(subnetName);
        private void HardwareWriteAdmission() => domains.HardwareNetwork.HardwareWriteAdmission();
        private IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
    }
}
