namespace TiaMcp.Adapters
{
    // A PLC object with its exact path; nested in PlcFoundationEngine before ARCH-4D-1. No native call.
    internal sealed class Located<T>
    {
        internal readonly string Path;
        internal readonly T Value;
        internal Located(string path, T value) { Path = path; Value = value; }
    }
}
