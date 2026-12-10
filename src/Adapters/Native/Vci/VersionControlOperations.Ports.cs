#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The version-control and Teamcenter facades (F33). Port shims: the moved bodies keep the engine member names they used
    // (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class VersionControlOperations
    {
        private readonly AdapterDomains domains;
        internal VersionControlOperations(AdapterDomains domains) => this.domains = domains;

        private string ReleaseKey => domains.Context.ReleaseKey;
        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private EngineeringProject? project => domains.Context.Project;
    }
}
