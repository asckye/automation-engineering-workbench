using System;
using System.IO;
using System.Linq;

// Keep the historical harness scenarios against the net10 implementations.
internal static class HostPortRunner
{
    internal static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "CLAUDE.md"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Harness requires a repository root.");
    }
    // FoundationHost honors the retired engine options only through the repository's
    // private cross-check route (src/Host/FoundationHost/HostOptions.cs) until P8-04l.
    internal static string CompatibilityRoot(string root) => Path.Combine(root, "bin-build", "engine-compat");
    private static readonly System.Collections.Generic.Dictionary<string, string> privateHosts =
        new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The private route accepts the development host only from the checkout's source build or the private output.
    // A pipeline's own copy of the development host (TIA_MCP_TEST_HOST_PATH, under the release TEMP; see
    // BuildReleasePipeline.CopyDevelopmentHost) is copied unchanged into the private output, once per process.
    internal static string PrivateHost(string host)
    {
        string root = RepositoryRoot(), compatibility = CompatibilityRoot(root), full = Path.GetFullPath(host);
        string directory = Path.GetDirectoryName(full)!;
        if (full.StartsWith(compatibility + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            new[] { "Release", "Debug" }.Any(configuration => string.Equals(directory,
                Path.GetFullPath(Path.Combine(root, TiaMcp.Tests.Shared.TestPaths.ProjectOutput("src/Host/FoundationHost", configuration, "net10.0"))),
                StringComparison.OrdinalIgnoreCase)))
            return full;
        lock (privateHosts)
        {
            if (privateHosts.TryGetValue(full, out var staged)) return staged;
            // Keyed by the copy's location and its host assembly, so two builds never share a directory.
            string assembly = Path.Combine(directory, Path.GetFileNameWithoutExtension(full) + ".dll");
            string key = Sha256Text(directory.ToUpperInvariant() + "|" + (File.Exists(assembly) ? Sha256(assembly) : "")).Substring(0, 16);
            string target = Path.Combine(compatibility, "harness-host", key);
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                string copy = Path.Combine(target, file.Substring(directory.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                if (!File.Exists(copy) || new FileInfo(copy).Length != new FileInfo(file).Length || Sha256(copy) != Sha256(file))
                    File.Copy(file, copy, true);
            }
            staged = Path.Combine(target, Path.GetFileName(full));
            if (Sha256(staged) != Sha256(full) || (File.Exists(assembly) && Sha256(Path.Combine(target, Path.GetFileName(assembly))) != Sha256(assembly)))
                throw new InvalidOperationException("Private host copy differs from its source: " + staged);
            privateHosts.Add(full, staged);
            return staged;
        }
    }

    private static string Sha256Text(string text)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }

    private static string Sha256(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
