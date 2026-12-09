namespace TiaMcp.Adapters
{
    // Stand-in for the PLC read facade (ARCH-4D-1 moved PlcNativeReadContracts.cs, PlcNativeSoftwareRead.cs, PlcSupplementaryRead.cs,
    // PlcOfflineChecks.cs and the navigation part of PlcFoundationEngine.Software.cs into PlcReadOperations; this project links none
    // of them). The linked engine partials still reach ReadSelection, Plcs, ReadProjectTree and ReadAttributes through the engine
    // stand-ins, as the product engine reaches them through its transitional forwarders, so only the type is needed here.
    public sealed partial class PlcReadOperations
    {
        internal PlcReadOperations(AdapterDomains domains) { }
    }
}
