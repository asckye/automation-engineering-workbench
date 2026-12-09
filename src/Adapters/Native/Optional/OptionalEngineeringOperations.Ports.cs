using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // The SiVArc, Startdrive and DCC facade (F29, F31). Port shims: the moved bodies keep the engine member names they used (ARCH-4 plan
    // section 1.2, recipe R2). No native call here, and no member names an optional Siemens product type (plan Q4): the optional
    // assemblies still load only inside the admission wrappers.
    public sealed partial class OptionalEngineeringOperations
    {
        private readonly AdapterDomains domains;
        internal OptionalEngineeringOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        // The per-request HmiSession, OptionalSession and LegacyOptionalAdapter still take the engine (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Owned by PlcOrganisationOperations since ARCH-4D-3.
        private IPlcOrganisationSession PlcB5Session => domains.PlcOrganisation.PlcB5Session;
    }
}
