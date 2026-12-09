namespace TiaMcp.Adapters
{
    // The CFC and optional-product facade (F32, F34). Port shims: the moved bodies keep the engine member names they used
    // (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class OptionalProductOperations
    {
        private readonly AdapterDomains domains;
        internal OptionalProductOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        // OptionalProductSession still takes the engine until ARCH-4D-5c (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
    }
}
