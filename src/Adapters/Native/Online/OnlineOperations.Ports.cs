using System.Collections.Generic;
using Siemens.Engineering.SW;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // The online facade (F22). Port shims: the moved bodies keep the engine member names they used (ARCH-4 plan section 1.2,
    // recipe R2). No native call here.
    public sealed partial class OnlineOperations
    {
        private readonly AdapterDomains domains;
        internal OnlineOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        private IPlcOrganisationSession? EngineeringPlcOrganisationSession => domains.Engine.EngineeringPlcOrganisationSession;
        private IEnumerable<PlcFoundationEngine.Located<PlcSoftware>> Plcs() => domains.Engine.Plcs();
        // PlcSessionPort still takes the engine until ARCH-4D-3 (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
    }
}
