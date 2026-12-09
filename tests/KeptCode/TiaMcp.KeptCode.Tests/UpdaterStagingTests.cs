using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TiaMcp.Updater;
using Xunit;

namespace TiaMcp.Engine.Tests
{
    public sealed class UpdaterStagingTests
    {
        // Drives the updater's own switch and rollback helpers on a directory package, without a delivery ZIP.
        [Fact]
        public void Backup_and_rollback_preserve_staging_without_copying_it()
        {
            string root = Path.GetFullPath(Path.Combine("bin-build/P6-67r/updater-fixture", Guid.NewGuid().ToString("N")));
            string install = Path.Combine(root, "install"), package = Path.Combine(root, "package");
            Write(install, "manifest/delivery.json", "{\"release\":\"1.0.0\",\"package\":\"pkg-v1\"}");
            Write(install, "owned.txt", "old owned content");
            Write(install, "staging/session/A.scl", "original staged content");
            Write(install, "exports/A.scl", "original output");
            Write(package, "manifest/delivery.json", "{\"release\":\"2.0.0\",\"package\":\"pkg-v2\"}");
            Write(package, "owned.txt", "new owned content");
            var delivered = new List<string> { "manifest/delivery.json", "owned.txt" };
            var rules = new DeliveryRules { Include = new RuleSet { Files = delivered }, RequiredFiles = delivered };
            var newFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in delivered) newFiles[file] = (string)Call("HashFile", Path.Combine(package, file))!;
            var options = new UpdaterOptions { InstallRoot = install };
            Action<string> say = _ => { };
            try
            {
                var verified = (string[])Call("VerifyPackage", package, rules, newFiles)!;
                Call("SwitchPackage", install, new DeliveryManifest { Release = "1.0.0", Package = "pkg-v1" }, package, rules, verified, newFiles,
                    options, say);
                string backup = Path.Combine(install, ".previous", "pkg-v1");
                Assert.False(Directory.Exists(Path.Combine(backup, "staging")));
                Assert.False(Directory.Exists(Path.Combine(backup, "exports")));
                Assert.Equal("old owned content", File.ReadAllText(Path.Combine(backup, "owned.txt")));
                Assert.Equal("new owned content", File.ReadAllText(Path.Combine(install, "owned.txt")));

                File.WriteAllText(Path.Combine(install, "exports", "A.scl"), "new output");
                File.WriteAllText(Path.Combine(install, "staging", "session", "A.scl"), "new staged content");
                Assert.Equal(0, (int)Call("Rollback", install, new DeliveryManifest { Release = "2.0.0", Package = "pkg-v2" },
                    Path.Combine(install, ".previous"), options, say, (Func<string, IList<string>>)(_ => Array.Empty<string>()))!);
                Assert.Equal("new staged content", File.ReadAllText(Path.Combine(install, "staging", "session", "A.scl")));
                Assert.Equal("old owned content", File.ReadAllText(Path.Combine(install, "owned.txt")));
                Assert.Equal("new output", File.ReadAllText(Path.Combine(install, "exports", "A.scl")));
            }
            finally { Directory.Delete(root, true); }
        }

        private static void Write(string root, string relative, string text)
        {
            string path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        private static object? Call(string name, params object?[] arguments)
        {
            var method = typeof(UpdaterEngine).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(nameof(UpdaterEngine), name);
            try { return method.Invoke(null, arguments); }
            catch (TargetInvocationException error) when (error.InnerException != null) { throw error.InnerException; }
        }
    }
}
