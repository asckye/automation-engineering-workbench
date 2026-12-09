using System;
using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Utilities;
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
    // Hardware devices, modules, the catalog and the legacy device writes (hardware-devices F18 apart from the service and user-group
    // rows, the F20 subnet rows, root SearchHardwareCatalog and AddDeviceWithFallback). Port shims: the moved bodies keep the engine
    // member names they used (ARCH-4 plan section 1.2, recipe R2). No native call here.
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
        // Still engine members until ARCH-4D-5b (HardwareAddressingSteps.cs, HardwareAml.cs, HardwareServices.cs).
        private Func<bool>? EngineeringProjectMissing => domains.Engine.EngineeringProjectMissing;
        private Func<string, object?>? ResolveEngineeringDevice => domains.Engine.ResolveEngineeringDevice;
        private T HardwareRequireUtility<T>(string identifier) where T : HardwareUtility => domains.Engine.HardwareRequireUtility<T>(identifier);
    }
}
