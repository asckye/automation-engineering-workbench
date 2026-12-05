namespace TiaMcp.FoundationHost.Tests;

internal static class FixtureDirectory
{
    internal static void Delete(string path, int retries = 4)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                ClearReadOnly(new DirectoryInfo(path));
                Directory.Delete(path, recursive: true);
                return;
            }
            // A disposed handle or an exited fixture's image mapping can briefly prevent deletion.
            catch (Exception error) when (attempt < retries && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void ClearReadOnly(FileSystemInfo entry)
    {
        var attributes = entry.Attributes;
        if ((attributes & FileAttributes.ReparsePoint) != 0) return;
        if ((attributes & FileAttributes.ReadOnly) != 0) entry.Attributes = attributes & ~FileAttributes.ReadOnly;
        if (entry is DirectoryInfo directory)
            foreach (var child in directory.EnumerateFileSystemInfos()) ClearReadOnly(child);
    }
}
