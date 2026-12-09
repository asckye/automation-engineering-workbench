using Siemens.Engineering.SW;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // PLC organisation, B5 documents/alarms/OPC UA and the root compile (plc-organisation, plc-software, plc-sources, plc-watch,
    // plc-technology, plc-integrity, plc-compile, plc-documents, plc-alarms, plc-opcua, root CompileSoftware). Port shims: the moved
    // bodies keep the engine member names they used (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class PlcOrganisationOperations
    {
        private readonly AdapterDomains domains;
        internal PlcOrganisationOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        private EngineeringProject Project() => domains.Context.RequireProject();
        // The per-request PlcSessionPort and PlcB5Adapter still take the engine (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Owned by HmiOperations since ARCH-4C-3 (seed HMI import).
        private HmiReply ExecuteHmi(HmiRequest request, bool dryRun = true) => domains.Hmi.ExecuteHmi(request, dryRun);
        // Owned by PlcReadOperations since ARCH-4D-1 (compile).
        private PlcReadCandidate<PlcSoftware> ReadSelection(string softwarePath) => domains.PlcRead.ReadSelection(softwarePath);
        private void RequireTargetOffline(PlcReadCandidate<PlcSoftware> selected) => domains.PlcRead.RequireTargetOffline(selected);
        private string[] CheckProjectOfflineProviders() => domains.PlcRead.CheckProjectOfflineProviders();
        // The shared result helper stays an engine member (compiler message traversal).
        private static void Depth(int depth) => PlcFoundationEngine.Depth(depth);
    }
}
