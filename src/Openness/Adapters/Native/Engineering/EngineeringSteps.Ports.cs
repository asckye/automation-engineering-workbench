using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // Port shims: the moved step bodies keep the engine member names they used (ARCH-4 plan section 1.2). No native call here.
    internal sealed partial class EngineeringSteps
    {
        private readonly AdapterDomains domains;
        internal EngineeringSteps(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private EngineeringProject Project() => domains.Context.RequireProject();
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Owned by HardwareDeviceOperations since ARCH-4D-5a.
        private bool HardwareProjectMissing() => domains.HardwareDevice.HardwareProjectMissing();
    }
}
