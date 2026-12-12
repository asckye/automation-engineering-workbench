using System.Collections.Generic;
namespace TiaMcp.Core.Protocol.Tests
{
    public sealed class BundleLayoutTests
    {
        public static IEnumerable<object[]> Anchors()
        {
            foreach (string key in new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" })
            {
                yield return new object[] { "runtime/v" + key };
                foreach (string configuration in new[] { "release", "debug" })
                    yield return new object[] { "artifacts/bin/TiaMcp.PlcWorker." + key + "/" + configuration };
            }
            yield return new object[] { "" };
            // Retired engine outputs keep their original configuration casing as negative inputs.
            foreach (string configuration in new[] { "Release", "Debug" })
                foreach (string output in new[] { "bin", "bin-v20" })
                    yield return new object[] { "src/Engine/" + output + "/" + configuration + "/net48" };
            foreach (string configuration in new[] { "release", "debug" })
            {
                yield return new object[] { "artifacts/bin/TiaMcp.FoundationHost/" + configuration };
                yield return new object[] { "artifacts/bin/TiaMcp.Harness/" + configuration };
                yield return new object[] { "artifacts/bin/TiaMcp.FoundationHost.Tests/" + configuration };
                yield return new object[] { "artifacts/bin/TiaOpenness.Gui/" + configuration };
            }
            yield return new object[] { "runtime/studio" };
        }

    }
}
