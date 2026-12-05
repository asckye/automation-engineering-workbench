using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using TiaMcp.Adapters.Contracts;

namespace TiaOpenness.Shared
{
    // Only wrap caller-input access before the native operation. Output publication
    // and native exceptions must retain their uncertain/partial outcome.
    internal static class NativeInputPolicy
    {
        private const string LocalPathRequired = "Network and device input paths are refused. Use a local or mapped drive path.";

        internal static string NormalizeSeparators(string path) => NativePathSelection.NormalizeSeparators(path);
        internal static string FullPath(string path) => NativePathSelection.FullPath(path);

        private static bool DosDeviceName(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            int start = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/')) + 1;
            if (start == 0 && trimmed.Length >= 2 && trimmed[1] == ':') start = 2;
            int end = trimmed.IndexOfAny(new[] { '.', ':' }, start);
            string name = trimmed.Substring(start, (end < 0 ? trimmed.Length : end) - start).TrimEnd(' ').ToUpperInvariant();
            return name is "CON" or "CONIN$" or "CONOUT$" or "PRN" or "AUX" or "NUL"
                || name.Length == 4 && name[3] is (>= '1' and <= '9') or '¹' or '²' or '³'
                && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal));
        }

        internal static void RequireLocal(string path, string parameter)
        {
            if (string.IsNullOrEmpty(path)) return;
            string candidate = path.TrimStart();
            static bool DeviceOrNetwork(string value) =>
                value.Length >= 2 && value[0] is '/' or '\\' && value[1] is '/' or '\\'
                || value.Length >= 4 && value[0] is '/' or '\\' && value[1] == '?' && value[2] == '?' && value[3] is '/' or '\\';
            bool inheritsDrive = candidate.Length < 2 || candidate[1] != ':';
            if (DeviceOrNetwork(candidate) || DosDeviceName(candidate)
                || Path.DirectorySeparatorChar == '\\' && inheritsDrive && DeviceOrNetwork(Environment.CurrentDirectory))
                throw new AdapterPreconditionException(LocalPathRequired, parameter);
            string fullPath = Read(parameter, () => FullPath(path.Replace('\\', Path.DirectorySeparatorChar)));
            if (DosDeviceName(fullPath)) throw new AdapterPreconditionException(LocalPathRequired, parameter);
            if (Path.DirectorySeparatorChar == '\\' && (File.Exists(fullPath) || Directory.Exists(fullPath)))
                RequireLocalFinalPath(fullPath, parameter, ProjectFileCanonicalizer.WindowsFinalPath);
        }

        internal static void RequireLocalFinalPath(string fullPath, string parameter, Func<string, string> resolve)
        {
            const string uncPrefix = @"\\?\UNC\";
            try
            {
                string final = resolve(fullPath);
                if (IsFinalDrivePath(final)) return;
                if (final.StartsWith(uncPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string driveRoot = resolve(Path.GetPathRoot(fullPath)!).TrimEnd('\\');
                    if (driveRoot.StartsWith(uncPrefix, StringComparison.OrdinalIgnoreCase)
                        && (string.Equals(final, driveRoot, StringComparison.OrdinalIgnoreCase)
                            || final.StartsWith(driveRoot + "\\", StringComparison.OrdinalIgnoreCase))) return;
                }
            }
            catch (Win32Exception error)
            {
                throw new AdapterPreconditionException("Network and device input paths are refused. Cannot verify a local drive path.", parameter, true, error);
            }
            throw new AdapterPreconditionException(LocalPathRequired, parameter);
        }

        internal static bool IsFinalDrivePath(string final) =>
            final.StartsWith(@"\\?\", StringComparison.Ordinal) && final.Length >= 7
            && final[4] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') && final[5] == ':' && final[6] == '\\';

        internal static T Read<T>(string parameter, Func<T> read, bool directory = false)
        {
            try { return read(); }
            catch (DirectoryNotFoundException error) when (directory)
            { throw new AdapterPreconditionException("The input directory does not exist.", parameter, true, error); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException || error is UnauthorizedAccessException
                || error is PathTooLongException || error is NotSupportedException || error is ArgumentException && error is not AdapterPreconditionException)
            { throw new AdapterPreconditionException("The input file cannot be read. Verify its path and read permissions.", parameter, true, error); }
            // A sharing violation or another I/O failure still happens before the native operation.
            catch (IOException error)
            {
                int code = error.HResult & 0xffff;
                if (code == 123) throw new AdapterPreconditionException("Invalid file path. Check its separators and JSON escaping.", parameter, true, error);
                string reason = code == 32 || code == 33
                    ? "The input file cannot be read now; another program may hold it open. Close it or pass a copy, then retry."
                    : "The input file could not be read. Verify its path and read permissions.";
                throw new AdapterPreconditionException(reason, parameter, false, error);
            }
        }

        // TIA Portal holds an open project file; a project path is checked for existence only.
        internal static void RequireExists(string path, string parameter)
            => Read(parameter, () =>
            {
                string full = FullPath(path);
                if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException(null, full);
                return true;
            });

        internal static FileStream OpenRead(string path, string parameter)
        {
            if (path?.Any(char.IsControl) == true)
                throw new AdapterPreconditionException("File paths cannot contain control characters. Check backslash escaping in the JSON path.", parameter);
            RequireLocal(path, parameter);
            return Read(parameter, () => new FileStream(FullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read));
        }

        internal static void RequireReadable(string path, string parameter, bool directory = false)
        {
            Read(parameter, () =>
            {
                if (directory)
                {
                    RequireLocal(path, parameter);
                    using (var entries = Directory.EnumerateFileSystemEntries(FullPath(path)).GetEnumerator()) entries.MoveNext();
                }
                else using (var stream = OpenRead(path, parameter)) { }
                return true;
            }, directory);
        }
    }
}
