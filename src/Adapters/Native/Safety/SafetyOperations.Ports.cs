namespace TiaMcp.Adapters
{
    // The Safety and Safety Validation facades (F30). Port shims: the moved bodies keep the engine member names they used
    // (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class SafetyOperations
    {
        private readonly AdapterDomains domains;
        internal SafetyOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        // The per-request Safety sessions still take the engine until ARCH-4D-5c (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
    }
}
