using System;
using System.Collections.Generic;
using System.IO;

namespace TiaMcp.Logic.Exchange
{
    internal static class DataBlockLayoutFiles
    {
        internal const long MaximumBytes = 64L * 1024 * 1024;
        private const int MaximumFiles = 2000;

        internal static string SearchRoot(string inputPath, string templatePath)
            => string.IsNullOrEmpty(templatePath) && !string.IsNullOrEmpty(inputPath) ? Path.GetDirectoryName(inputPath) ?? "" : templatePath;

        // The reader and the approval snapshot consume exactly the same bounded set of streams.
        internal static IEnumerable<T> Read<T>(string templatePath, Func<string, Stream, T> read, Action searchLimit)
        {
            if (!Path.IsPathRooted(templatePath)) throw new ArgumentException("Absolute UDT export path required.", nameof(templatePath));
            IEnumerable<string> files = Directory.Exists(templatePath) ? XmlFiles(new DirectoryInfo(templatePath)) : new[] { templatePath };
            long bytes = 0;
            int count = 0;
            foreach (string path in files)
            {
                if (!IsXml(path)) throw new ArgumentException("The UDT export must be an XML file or directory.", nameof(templatePath));
                if (++count > MaximumFiles) { searchLimit(); yield break; }
                using var stream = File.OpenRead(path);
                if (stream.Length > MaximumBytes - bytes) { searchLimit(); yield break; }
                bytes += stream.Length;
                yield return read(path, stream);
            }
        }

        private static bool IsXml(string path) => Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<string> XmlFiles(DirectoryInfo root)
        {
            var directories = new Stack<DirectoryInfo>();
            directories.Push(root);
            while (directories.Count != 0)
            {
                foreach (var entry in directories.Pop().EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo child) directories.Push(child);
                    else if (IsXml(entry.Name)) yield return entry.FullName;
                }
            }
        }
    }
}
