using TiaMcp.Adapters.Contracts;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The root PLC reads and block paging (root rows, plc-paging). Port shims: the moved bodies keep the engine member names they
    // used (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class PlcReadOperations
    {
        private readonly AdapterDomains domains;
        internal PlcReadOperations(AdapterDomains domains) => this.domains = domains;

        private string ReleaseKey => domains.Context.ReleaseKey;
        private EngineeringProject? project => domains.Context.Project;
        private EngineeringProject Project() => domains.Context.RequireProject();
        // The shared result helpers stay engine members (the root BindProject and the exchange partials use them).
        private static string Child(string path, string name) => PlcFoundationEngine.Child(path, name);
        private static PlcObjectInfo Info(string path, string name, string kind) => PlcFoundationEngine.Info(path, name, kind);
        private static void Depth(int depth) => PlcFoundationEngine.Depth(depth);
    }
}
