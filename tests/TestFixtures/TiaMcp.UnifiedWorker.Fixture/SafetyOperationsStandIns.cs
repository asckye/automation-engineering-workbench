namespace TiaMcp.Adapters
{
    // Stand-in for src/Adapters/Native/Safety/SafetyOperations.Ports.cs: the linked SafetyOperations.cs reaches the same shim names.
    public sealed partial class SafetyOperations
    {
        private readonly PlcFoundationEngine engine;
        internal SafetyOperations(PlcFoundationEngine engine) => this.engine = engine;
        private string ReleaseKey => engine.ReleaseKey;
        private PlcFoundationEngine domains => engine;
        private void Check() => engine.Check();
    }
}
