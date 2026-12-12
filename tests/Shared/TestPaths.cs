using System;
using System.IO;

namespace TiaMcp.Tests.Shared
{
    public static class TestPaths
    {
        public static string RepositoryRoot(string start)
        {
            for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "manifest", "package-manifest.json")) &&
                    (File.Exists(Path.Combine(directory.FullName, ".git")) || Directory.Exists(Path.Combine(directory.FullName, ".git"))))
                    return directory.FullName;
            throw new DirectoryNotFoundException("Test output must be inside this repository: " + start);
        }

        public static string RegisteredOutput(string isolatedOutput)
        {
            if (string.Equals(Path.GetFullPath(isolatedOutput).TrimEnd('\\', '/'), AppContext.BaseDirectory.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                && Environment.GetEnvironmentVariable("TIA_MCP_TEST_REGISTERED_OUTPUT") is string registered)
                isolatedOutput = registered;
            var directory = new DirectoryInfo(isolatedOutput);
            if (directory.Parent?.Parent?.Parent?.Parent?.Name == "check-all")
            {
                var bin = directory.Parent.Parent.Parent.Parent.Parent!;
                return Path.Combine(bin.FullName, directory.Parent.Name, directory.Name);
            }
            return isolatedOutput;
        }

        public static string WorkerFixture(string project, string file, string framework = "net10.0", string configuration = "Release") =>
            Environment.GetEnvironmentVariable("TIA_MCP_TEST_WORKER_FIXTURE_ROOT") is string fixtures
                ? Path.Combine(fixtures, project, file)
                : Path.Combine(RepositoryRoot(AppContext.BaseDirectory), "tests", "TestFixtures", project, OutputFolder, configuration, framework, file);

        // Development output folders: the only place in the test tree that knows the bin/obj folder names and the
        // <project>/bin[/<release>]/<configuration>/<framework> shape. Project is repository-relative or absolute; joined with '/'.
        private const string OutputFolder = "bin";
        private const string IntermediateFolder = "obj";

        public static string ProjectOutput(string project, string configuration, string framework) =>
            project.TrimEnd('/', '\\') + "/" + OutputFolder + "/" + configuration + "/" + framework;

        public static string ProjectOutput(string project, string releaseKey, string configuration, string framework) =>
            project.TrimEnd('/', '\\') + "/" + OutputFolder + "/" + releaseKey + "/" + configuration + "/" + framework;

        // Skip-list predicate for one path segment (ordinal, as the skip lists compared before).
        public static bool IsOutputFolder(string name) => name == OutputFolder || name == IntermediateFolder;

        // Parallel shard processes share one output directory, and their worker fixtures hash this file at startup.
        // File.WriteAllText truncates it in place, so another process could hash an empty file or be refused by the
        // writer's handle and exit before its handshake. Write the content once and replace the file atomically.
        public static void WriteFixtureFile(string path, string content)
        {
            for (int attempt = 0; ; attempt++)
            {
                string scratch = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "fixture-write-" + Guid.NewGuid().ToString("N"));
                string temporary = Path.Combine(scratch, Path.GetFileName(path));
                try
                {
                    if (File.Exists(path) && File.ReadAllText(path) == content) return;
                    Directory.CreateDirectory(scratch);
                    File.WriteAllText(temporary, content);
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                    return;
                }
                catch (Exception error) when ((error is IOException || error is UnauthorizedAccessException) && attempt < 100)
                {
                    // Another process is reading or replacing the file; its content is checked again.
                    System.Threading.Thread.Sleep(10);
                }
                finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
            }
        }
    }
}
