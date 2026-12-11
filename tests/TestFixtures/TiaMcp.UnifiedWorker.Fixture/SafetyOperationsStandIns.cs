namespace TiaMcp.Adapters
{
    // Stand-in for src/Openness/Adapters/Native/Safety/SafetyOperations.Ports.cs: the linked SafetyOperations.cs reaches the same shim names.
    public sealed partial class SafetyOperations
    {
        private readonly AdapterRoot engine;
        internal SafetyOperations(AdapterRoot engine) => this.engine = engine;
        private string ReleaseKey => engine.ReleaseKey;
        private AdapterRoot domains => engine;
        private void Check() => engine.Check();
    }
}
