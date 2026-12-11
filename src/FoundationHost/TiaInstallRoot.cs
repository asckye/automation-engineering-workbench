using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;
using TiaMcp.Versioning;

namespace TiaMcp.FoundationHost;

// Lookup order for one installed TIA Portal release: environment TiaPortalLocation, registry
// _InstalledSW\TIAP<ver>\{TIA_Opns,Global} value Path (64-bit then 32-bit view), then the default Siemens\Automation\<InstallFolder>
// under Program Files and Program Files (x86). A release keyed by its major version alone (V16-V21, not V14 SP1 or V15.1) then tries a
// minor-update installation of that major, highest update first: registry TIAP<major>.<n> or TIAP<major>_<n>, then the folder
// Portal V<major>.<n> or Portal V<major>_<n>. These minor-update names come from a V21.1 user report (issue #31) and are not yet
// confirmed on a real installation. The caller's predicate accepts a candidate or the lookup goes on: readiness requires the release's
// own Openness API identity (so a V21.1 installation is accepted for V21 only through its PublicAPI\V21 compatibility API), the offline
// help search a local Help folder (HelpRoot). UNC paths and network drives are refused.
internal static class TiaInstallRoot
{
    internal const string EnvironmentSource = "environment";
    private const string InstalledSoftware = @"SOFTWARE\Siemens\Automation\_InstalledSW";

    // The machine facts the lookup reads: TiaPortalLocation, the Path values of one _InstalledSW subkey, the _InstalledSW subkey names
    // and the Program Files roots. Tests substitute them.
    internal sealed record MachineView(string? Configured, Func<string, IReadOnlyList<string?>> RegistryPaths,
        Func<IReadOnlyCollection<string>> InstalledKeys, IReadOnlyList<string> ProgramRoots);

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(string releaseKey)
    {
        var release = TiaVersionCatalog.Get(releaseKey);
        return Find(release, (root, source) => HelpRoot(release, root, source));
    }

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(TiaVersionDescriptor release, Func<string?, string, string?> accept)
    {
        if (!OperatingSystem.IsWindows()) return new(null, null);
        return Find(release, accept, new MachineView(Environment.GetEnvironmentVariable("TiaPortalLocation"), RegistryPaths, InstalledKeys,
            new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }));
    }

    internal static FoundationPassiveDiagnostics.InstallationLocation Find(TiaVersionDescriptor release, Func<string?, string, string?> accept,
        MachineView machine)
    {
        if (accept(machine.Configured, EnvironmentSource) is { } exact) return new(exact, EnvironmentSource);
        string version = release.Key == "15.1" ? "15_1" : release.MajorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var path in machine.RegistryPaths("TIAP" + version))
            if (accept(path, "registry") is { } fromRegistry) return new(fromRegistry, "registry");
        var roots = machine.ProgramRoots.Where(root => !string.IsNullOrWhiteSpace(root)).ToArray();
        foreach (var root in roots)
            if (accept(Path.Combine(root, "Siemens", "Automation", release.InstallFolder), "default-folder") is { } fromDefault)
                return new(fromDefault, "default-folder");
        if (!HasMinorUpdates(release)) return new(null, null);
        foreach (var key in machine.InstalledKeys().Select(name => (Name: name, Update: MinorUpdate(name, "TIAP" + release.Key)))
                     .Where(key => key.Update != null).OrderByDescending(key => key.Update).Select(key => key.Name)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var path in machine.RegistryPaths(key))
            if (accept(path, "registry") is { } fromUpdateKey) return new(fromUpdateKey, "registry");
        foreach (var folder in roots.SelectMany(root => UpdateFolders(release, Path.Combine(root, "Siemens", "Automation")))
                     .OrderByDescending(folder => folder.Update).Select(folder => folder.Path))
            if (accept(folder, "default-folder") is { } fromUpdateFolder) return new(fromUpdateFolder, "default-folder");
        return new(null, null);
    }

    // True for the release's own folder name and, for V16-V21, a minor-update folder of the same major (e.g. "Portal V21.1").
    internal static bool IsReleaseFolder(TiaVersionDescriptor release, string name)
        => string.Equals(name, release.InstallFolder, StringComparison.OrdinalIgnoreCase)
            || HasMinorUpdates(release) && MinorUpdate(name, "Portal V" + release.Key) != null;

    private static bool HasMinorUpdates(TiaVersionDescriptor release)
        => release.Key == release.MajorVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // "<prefix>.<n>" or "<prefix>_<n>" with n >= 1 yields n; anything else (including the exact release name) yields null.
    private static int? MinorUpdate(string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length < prefix.Length + 2) return null;
        char separator = name[prefix.Length];
        string digits = name[(prefix.Length + 1)..];
        return (separator == '.' || separator == '_') && digits.All(char.IsAsciiDigit) && int.TryParse(digits,
            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int update) && update > 0
            ? update : null;
    }

    private static IEnumerable<(string Path, int Update)> UpdateFolders(TiaVersionDescriptor release, string automation)
    {
        try
        {
            if (!Directory.Exists(automation)) return Array.Empty<(string, int)>();
            return Directory.EnumerateDirectories(automation, "Portal V" + release.Key + "*")
                .Select(path => (Path: path, Update: MinorUpdate(Path.GetFileName(path), "Portal V" + release.Key)))
                .Where(folder => folder.Update != null).Select(folder => (folder.Path, folder.Update!.Value)).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            /* swallow(env-probe): an unreadable Siemens\Automation folder holds no usable minor-update installation. */
            return Array.Empty<(string, int)>();
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string?> RegistryPaths(string keyName)
    {
        var paths = new List<string?>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var section in new[] { "TIA_Opns", "Global" })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(InstalledSoftware + "\\" + keyName + "\\" + section);
                paths.Add(key?.GetValue("Path") as string);
            }
            catch (UnauthorizedAccessException) /* swallow(env-probe): the other registry view remains available for the exact release lookup. */ { }
            catch (System.Security.SecurityException) /* swallow(env-probe): the other registry view remains available for the exact release lookup. */ { }
            catch (IOException) /* swallow(env-probe): an unreadable registry view does not rule out the other view or default install folder. */ { }
        }
        return paths;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyCollection<string> InstalledKeys()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(InstalledSoftware);
                if (key != null) names.UnionWith(key.GetSubKeyNames());
            }
            catch (UnauthorizedAccessException) /* swallow(env-probe): the other registry view may still list a minor-update installation. */ { }
            catch (System.Security.SecurityException) /* swallow(env-probe): the other registry view may still list a minor-update installation. */ { }
            catch (IOException) /* swallow(env-probe): an unreadable registry view does not rule out the other view or the install folders. */ { }
        }
        return names;
    }

    // An installation folder for the help search, without the Openness PublicAPI check: a local folder that is not a link and holds a
    // local Help folder that is not a link. TiaPortalLocation is not release-specific, so from the environment the folder must also be
    // named after this release (InstallFolder, e.g. "Portal V21", or its minor update, e.g. "Portal V21.1"); otherwise the lookup goes on
    // to the registry and default folder.
    internal static string? HelpRoot(TiaVersionDescriptor release, string? root, string source)
    {
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith("\\\\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? driveRoot = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(driveRoot) || new DriveInfo(driveRoot).DriveType == DriveType.Network) return null;
            if (source == EnvironmentSource && !IsReleaseFolder(release, Path.GetFileName(full))) return null;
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
