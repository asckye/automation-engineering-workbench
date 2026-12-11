using System.Collections.Generic;
using Siemens.Engineering.SW.Blocks;

namespace TiaMcp.Adapters
{
    // Port shims for the statics the lifted session bodies call unqualified (ARCH-4 plan section 1.2); TryGetEngineeringAttribute is
    // owned by HardwareDeviceOperations since ARCH-4D-5a. No native call here.
    internal sealed partial class PlcSessionPort
    {
        private static object? TryGetEngineeringAttribute(object target, string attributeName)
            => HardwareDeviceOperations.TryGetEngineeringAttribute(target, attributeName);
        private static string Child(string path, string name) => AdapterRoot.Child(path, name);
        private static void Depth(int depth) => AdapterRoot.Depth(depth);
        private static IEnumerable<Located<PlcBlockGroup>> BlockGroups(PlcBlockGroup group, string path = "", int depth = 0)
            => PlcReadOperations.BlockGroups(group, path, depth);
    }
}
