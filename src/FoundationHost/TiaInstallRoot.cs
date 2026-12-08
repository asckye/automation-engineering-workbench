using System.IO;
using Microsoft.Win32;
using TiaMcp.Versioning;

namespace TiaMcp.FoundationHost;

// Lookup order for one installed TIA Portal release: environment TiaPortalLocation, registry
// _InstalledSW\TIAP<ver>\{TIA_Opns,Global} value Path (64-bit then 32-bit view), then the default Siemens\Automation\<InstallFolder>
// under Program Files and Program Files (x86). The caller's predicate accepts a candidate or the lookup goes on: readiness requires
// the release's Openness PublicAPI, the offline help search a local Help folder (HelpRoot). UNC paths and network drives are refused.
internal static class TiaInstallRoot
{
    internal const string EnvironmentSource = "environment";

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(string releaseKey)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        return Find(release, (root, source) => HelpRoot(release, root, source));
    }

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(TiaVersionDescriptor release, Func<string?, string, string?> accept)
    {
        if (!OperatingSystem.IsWindows()) return new(null, null);
        string? configured = Environment.GetEnvironmentVariable("TiaPortalLocation");
        if (accept(configured, EnvironmentSource) is { } exact) return new(exact, EnvironmentSource);
        string version = release.Key == "15.1" ? "15_1" : release.MajorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var section in new[] { "TIA_Opns", "Global" })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(@"SOFTWARE\Siemens\Automation\_InstalledSW\TIAP" + version + "\\" + section);
                if (accept(key?.GetValue("Path") as string, "registry") is { } fromRegistry) return new(fromRegistry, "registry");
            }
            catch (UnauthorizedAccessException) /* swallow(env-probe): the other registry view remains available for the exact release lookup. */ { }
            catch (System.Security.SecurityException) /* swallow(env-probe): the other registry view remains available for the exact release lookup. */ { }
            catch (IOException) /* swallow(env-probe): an unreadable registry view does not rule out the other view or default install folder. */ { }
        }
        foreach (var root in new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            if (accept(Path.Combine(root, "Siemens", "Automation", release.InstallFolder), "default-folder") is { } fromDefault)
                return new(fromDefault, "default-folder");
        }
        return new(null, null);
    }

    // An installation folder for the help search, without the Openness PublicAPI check: a local folder that is not a link and holds a
    // local Help folder that is not a link. TiaPortalLocation is not release-specific, so from the environment the folder must also be
    // named after this release (InstallFolder, e.g. "Portal V21"); otherwise the lookup goes on to the registry and default folder.
    internal static string? HelpRoot(TiaVersionDescriptor release, string? root, string source)
    {
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? driveRoot = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(driveRoot) || new DriveInfo(driveRoot).DriveType == DriveType.Network) return null;
            if (source == EnvironmentSource && !string.Equals(Path.GetFileName(full), release.InstallFolder, StringComparison.OrdinalIgnoreCase))
                return null;
            return LocalFolder(full) && LocalFolder(Path.Combine(full, "Help")) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security
                .SecurityException or NotSupportedException)
        {
            /* swallow(env-probe): an unusable local install path is not evidence of an installation. */
            return null;
        }
    }

    private static bool LocalFolder(string path)
    {
        var folder = new DirectoryInfo(path);
        return folder.Exists && (folder.Attributes & FileAttributes.ReparsePoint) == 0;
    }
}
