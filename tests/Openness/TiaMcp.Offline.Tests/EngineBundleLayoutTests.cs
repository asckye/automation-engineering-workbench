using System;
using System.IO;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    public sealed class EngineBundleLayoutTests : IDisposable
    {
        private readonly string scratch = Path.Combine(Path.GetTempPath(), "engine layout 中文 " + Guid.NewGuid().ToString("N"));
        private static string At(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        private static void Put(string root, string relative)
        {
            string path = At(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fixture");
        }

        [Theory]
        [InlineData("Release", "bin", "20")]
        [InlineData("Release", "bin-v20", "21")]
        [InlineData("Debug", "bin", "20")]
        [InlineData("Debug", "bin-v20", "21")]
        [InlineData("Release", "bin", "19")]
        [InlineData("Debug", "bin-v20", "19")]
        public void Development_routing_keeps_the_formal_configuration(string configuration, string bin, string release)
        {
            Put(scratch, "manifest/package-manifest.json");
            string retired = Directory.CreateDirectory(At(scratch, "src/Engine/" + bin + "/" + configuration + "/net48")).FullName;
            string pivot = configuration.ToLowerInvariant();
            string workerOutput = Directory.CreateDirectory(At(scratch, "artifacts/bin/TiaMcp.PlcWorker.14sp1/" + pivot)).FullName;
            const string host = "TiaMcp.FoundationHost.exe";
            string worker = "TiaMcp.PlcWorker." + release + ".exe";
            string runtime = "runtime/v" + release + "/";
            foreach (string root in new[] { scratch, scratch + Path.DirectorySeparatorChar + "." + Path.DirectorySeparatorChar })
            {
                Assert.Equal(At(root, runtime + host), BundleLayout.HostExecutablePath(root, release, retired));
                Assert.Equal(At(root, runtime + "worker/" + worker), BundleLayout.ResolveWorkerPath(root, release, retired));
                Assert.Equal(At(root, "artifacts/bin/TiaMcp.FoundationHost/" + pivot + "/" + host),
                    BundleLayout.HostExecutablePath(root, release, workerOutput));
                Assert.Equal(At(root, "artifacts/bin/TiaMcp.PlcWorker." + release + "/" + pivot + "/" + worker),
                    BundleLayout.ResolveWorkerPath(root, release, workerOutput));
            }
        }

        public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
    }
}
