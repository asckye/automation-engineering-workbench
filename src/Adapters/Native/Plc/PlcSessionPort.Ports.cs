using System.Collections.Generic;
using Siemens.Engineering.SW.Blocks;

namespace TiaMcp.Adapters
{
    // Port shims for the engine statics the lifted session bodies call unqualified (ARCH-4 plan section 1.2). No native call here.
    internal sealed partial class PlcSessionPort
    {
        private static object? TryGetEngineeringAttribute(object target, string attributeName)
            => PlcFoundationEngine.TryGetEngineeringAttribute(target, attributeName);
        private static string Child(string path, string name) => PlcFoundationEngine.Child(path, name);
        private static void Depth(int depth) => PlcFoundationEngine.Depth(depth);
        private static IEnumerable<PlcFoundationEngine.Located<PlcBlockGroup>> BlockGroups(PlcBlockGroup group, string path = "", int depth = 0)
            => PlcFoundationEngine.BlockGroups(group, path, depth);
    }
}
