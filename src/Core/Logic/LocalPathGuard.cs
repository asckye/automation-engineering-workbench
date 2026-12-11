using System;
using System.IO;

namespace TiaMcp.Logic
{
    // Shared local-path rules: absolute drive paths only, no UNC shares or mapped network drives, no links or reparse points.
    internal static class LocalPathGuard
    {
        internal static string Absolute(string path, string parameter)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path.StartsWith("\\\\", StringComparison.Ordinal)
                || Path.DirectorySeparatorChar == '\\' && (path.Length < 3 || path[1] != ':' || path[2] is not ('\\' or '/')))
                throw new ArgumentException("An absolute local path is required.", parameter);
            return Path.GetFullPath(path);
        }

        internal static void Safe(string path)
        {
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent)) Safe(parent);
            if (Attributes(path, optionalProbe: true) is FileAttributes attributes && (attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Links and reparse points are prohibited.", nameof(path));
        }

        // Absolute + Safe, and the drive must not be a mapped network drive.
        internal static string RequireLocal(string path, string parameter)
        {
            path = Absolute(path, parameter);
            string? root = Path.GetPathRoot(path);
            if (Path.DirectorySeparatorChar == '\\' && !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network)
                throw new ArgumentException("Network drives are prohibited.", parameter);
            Safe(path);
            return path;
        }

        internal static FileAttributes? Attributes(string path, bool optionalProbe = false)
        {
            try { return File.GetAttributes(path); }
            catch (IOException ex) when (optionalProbe || ex is FileNotFoundException or DirectoryNotFoundException)
            { /* swallow(probe-optional): missing paths have no attributes. Safe also treats failed existence probes as absent. */ return null; }
            catch (UnauthorizedAccessException) when (optionalProbe)
            { /* swallow(probe-optional): Safe treats inaccessible paths as absent. Inventory and state reads propagate access failures. */ return null; }
        }
    }
}
