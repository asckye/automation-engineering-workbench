using System;
using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using TiaMcp.Adapters.Contracts;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The project-security facade (F07). Port shims: the moved bodies keep the engine member names they used (ARCH-4 plan section 1.2,
    // recipe R2). No native call here.
    public sealed partial class ProjectSecurityOperations
    {
        private readonly AdapterDomains domains;
        internal ProjectSecurityOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private EngineeringProject? project => domains.Context.Project;
        // The per-request SecuritySession still takes the engine (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
        // Owned by EngineeringSteps since ARCH-4B-1.
        private HardwareAddressingReply RunHmiStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject,
            bool writing = true) => domains.Steps.RunHmiStep(tool, action, requiresProject, writing);
        // Owned by HardwareNetworkOperations since ARCH-4D-4.
        private static IEngineeringServiceProvider HardwareServiceProvider(object target) => HardwareNetworkOperations.HardwareServiceProvider(target);
        private static object? HardwareFindOnFresh(Func<object> composition, string name, Dictionary<string, object?> meta, string phase)
            => HardwareNetworkOperations.HardwareFindOnFresh(composition, name, meta, phase);
        private static int? HardwareCountOnFresh(Func<object> composition, Dictionary<string, object?> meta, string key)
            => HardwareNetworkOperations.HardwareCountOnFresh(composition, meta, key);
        private IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        // Still engine members until their domain steps (ARCH-4D-5a/b Hardware).
        private Device? HardwareLegacyDevice(string devicePath) => domains.Engine.HardwareLegacyDevice(devicePath);
        private static IEnumerable<(DeviceItem Item, string Path)> HardwareTraverseDeviceItems(DeviceItem root, string path)
            => PlcFoundationEngine.HardwareTraverseDeviceItems(root, path);
    }
}
