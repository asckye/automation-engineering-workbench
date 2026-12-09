namespace TiaMcp.Adapters
{
    // Stand-in for the PLC exchange facade (ARCH-4D-2 moved the PLC export, import and create files into PlcExchangeOperations; this
    // project links only Plc/PlcExchangeOperations.Software.Import.cs, whose statics need no instance). The linked WorkerFamilyCallbacks.cs
    // and PlcSessionPort callers still reach the export-path callbacks through the engine stand-in, as the product engine reaches them
    // through its transitional forwarders, so only the constructor is needed here.
    public sealed partial class PlcExchangeOperations
    {
        internal PlcExchangeOperations(AdapterDomains domains) { }
    }
}
