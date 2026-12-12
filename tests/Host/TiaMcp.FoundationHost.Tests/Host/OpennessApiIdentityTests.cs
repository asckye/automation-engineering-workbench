using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using TiaMcp.Versioning;
using Xunit;
using HostDoctorProbe = TiaMcp.FoundationHost.HostDoctorProbe;

namespace TiaMcp.FoundationHost.Tests;

// Issue #31: one Openness API identity rule for server readiness and the doctor, and the V21 release finding a V21.1 installation.
// The V21.1 compatibility API is the OpennessCompatibilityApi fixture (Siemens.Engineering.Base 21.0.0.0, file version 2101.0.147.1, the
// values read from the V21.1 PublicAPI\V21\net48 copy) and the plain V21 API the OpennessV21Api fixture (21.0.0.0, file version
// 2100.0.121.1, from the V21 SDK); other identities are emitted per test. No Siemens binary is copied.
// The collection runs alone because one case sets the process-wide TiaPortalLocation.
[Collection(BundleSelectionCollection.Name)]
public sealed class OpennessApiIdentityTests : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "openness-api-identity-" + Guid.NewGuid().ToString("N"));
    private readonly string? previousLocation = Environment.GetEnvironmentVariable("TiaPortalLocation");
    private static readonly TiaVersionDescriptor V21 = TiaVersionCatalog.Get("21");

    private static string CompatibilityApi => Path.Combine(AppContext.BaseDirectory, "openness-compatibility-api", "Siemens.Engineering.Base.dll");
    private static string V21Api => Path.Combine(AppContext.BaseDirectory, "openness-v21-api", "Siemens.Engineering.Base.dll");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TiaPortalLocation", previousLocation);
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
    }

    [Fact]
    public void Server_readiness_accepts_the_v21_compatibility_api_of_a_v21_1_installation()
    {
        var file = FileVersionInfo.GetVersionInfo(CompatibilityApi);
        Assert.Equal("2101.0.147.1", file.FileVersion);
        Assert.Equal(new Version(21, 0, 0, 0), AssemblyName.GetAssemblyName(CompatibilityApi).Version);
        string install = Path.Combine(scratch, "Portal V21.1");
        string api = CopyCompatibilityApi(install);
        var readiness = FoundationPassiveDiagnostics.Readiness("21", install, "host-option",
            _ => throw new InvalidOperationException("A host API directory must not fall back to the registry."), () => true);
        Assert.True((bool)readiness["ready"]!, readiness.ToJsonString());
        Assert.Equal(api, (string?)readiness["environment"]!["tiaInstallPath"]);
        Assert.True(HostDoctorProbe.ProbeAssemblies(V21, api).Ok);
    }

    [Theory]
    [InlineData("compatibility", "Siemens.Engineering.Base", "21.0.0.0", true)]
    [InlineData("v21", "Siemens.Engineering.Base", "21.0.0.0", true)]
    [InlineData("v21.1-native", "Siemens.Engineering.Base", "21.1.0.0", false)]
    [InlineData("v20-in-v21-folder", "Siemens.Engineering.Base", "20.0.0.0", false)]
    public void Doctor_and_server_readiness_agree_on_the_api_identity_in_a_v21_folder(string name, string assembly, string version, bool accepted)
    {
        string install = Path.Combine(scratch, name);
        string api = name switch {
            "compatibility" => CopyFixture(CompatibilityApi, "2101.0.147.1", install),
            "v21" => CopyFixture(V21Api, "2100.0.121.1", install),
            _ => EmitApi(ApiDirectory(install), assembly, version)
        };
        var doctor = HostDoctorProbe.ProbeAssemblies(V21, api);
        var readiness = FoundationPassiveDiagnostics.Readiness("21", install, "host-option",
            _ => new FoundationPassiveDiagnostics.InstallationLocation(null, null), () => true);
        Assert.Equal(accepted, doctor.Ok);
        Assert.Equal(accepted, (bool)readiness["ready"]!);
        if (!accepted) Assert.Contains("version mismatch", doctor.Problem);
    }

    [Fact]
    public void Every_release_accepts_its_own_api_identity_and_refuses_every_other()
    {
        var releases = TiaVersionCatalog.All.ToArray();
        foreach (var release in releases)
        {
            foreach (var other in releases)
                Assert.Equal(release.Key == other.Key, release.MatchesApiAssembly(Identity(other.ApiAssembly, other.ApiVersion)));
            // The native V21.1 API and a same-version assembly under another name are refused everywhere.
            Assert.False(release.MatchesApiAssembly(Identity("Siemens.Engineering.Base.dll", "21.1.0.0")));
            Assert.False(release.MatchesApiAssembly(Identity("Siemens.Engineering.Hmi.dll", release.ApiVersion)));
        }
    }

    [Fact]
    public void Lookup_finds_a_v21_1_folder_for_v21_only_when_portal_v21_is_absent()
    {
        string root = Path.Combine(scratch, "program-files");
        string automation = Path.Combine(root, "Siemens", "Automation");
        string update = Directory.CreateDirectory(Path.Combine(automation, "Portal V21.1")).FullName;
        Directory.CreateDirectory(Path.Combine(automation, "Portal V211"));
        var machine = new TiaInstallRoot.MachineView(null, _ => Array.Empty<string?>(), () => Array.Empty<string>(), new[] { root });
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(update, "default-folder"), TiaInstallRoot.Find(V21, Existing, machine));
        string newer = Directory.CreateDirectory(Path.Combine(automation, "Portal V21_2")).FullName;
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(newer, "default-folder"), TiaInstallRoot.Find(V21, Existing, machine));
        string exact = Directory.CreateDirectory(Path.Combine(automation, "Portal V21")).FullName;
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(exact, "default-folder"), TiaInstallRoot.Find(V21, Existing, machine));
        // The caller's predicate still decides: a refused minor-update folder ends the lookup without a result.
        Directory.Delete(exact);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(null, null), TiaInstallRoot.Find(V21, (_, _) => null, machine));
    }

    [Fact]
    public void Lookup_tries_minor_update_registry_keys_after_the_exact_key_highest_first()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["TIAP21.1"] = Path.Combine(scratch, "registry", "Portal V21.1"), ["TIAP21_3"] = Path.Combine(scratch, "registry", "Portal V21_3"),
            ["TIAP20.1"] = Path.Combine(scratch, "registry", "Portal V20.1"), ["TIAP210"] = Path.Combine(scratch, "registry", "Portal V210") };
        foreach (var path in paths.Values) Directory.CreateDirectory(path);
        var asked = new List<string>();
        var machine = new TiaInstallRoot.MachineView(null, key => {
            asked.Add(key);
            return paths.TryGetValue(key, out var path) ? new[] { (string?)path } : new string?[] { null, null };
        }, () => paths.Keys.ToArray(), Array.Empty<string>());
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(paths["TIAP21_3"], "registry"), TiaInstallRoot.Find(V21, Existing, machine));
        Assert.Equal(new[] { "TIAP21", "TIAP21_3" }, asked);
        asked.Clear();
        var found = TiaInstallRoot.Find(V21, (path, source) => path == paths["TIAP21_3"] ? null : Existing(path, source), machine);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(paths["TIAP21.1"], "registry"), found);
        Assert.Equal(new[] { "TIAP21", "TIAP21_3", "TIAP21.1" }, asked);
    }

    [Theory]
    [InlineData("15.1", "TIAP15.2", "Portal V15.2")]
    [InlineData("15.1", "TIAP15_1.1", "Portal V15_1.1")]
    [InlineData("14sp1", "TIAP14.1", "Portal V14.1")]
    public void Lookup_never_applies_the_minor_update_rule_to_v15_1_or_v14_sp1(string releaseKey, string key, string folder)
    {
        string root = Path.Combine(scratch, "program-files");
        string candidate = Directory.CreateDirectory(Path.Combine(root, "Siemens", "Automation", folder)).FullName;
        var machine = new TiaInstallRoot.MachineView(null, name => name == key ? new[] { (string?)candidate } : Array.Empty<string?>(),
            () => new[] { key }, new[] { root });
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(null, null),
            TiaInstallRoot.Find(TiaVersionCatalog.Get(releaseKey), Existing, machine));
        Assert.False(TiaInstallRoot.IsReleaseFolder(TiaVersionCatalog.Get(releaseKey), folder));
    }

    [Fact]
    public void Help_lookup_accepts_a_v21_1_folder_named_by_tia_portal_location_for_v21_only()
    {
        string install = Directory.CreateDirectory(Path.Combine(scratch, "Portal V21.1", "Help")).Parent!.FullName;
        Environment.SetEnvironmentVariable("TiaPortalLocation", install);
        Assert.Equal(new FoundationPassiveDiagnostics.InstallationLocation(install, "environment"), TiaInstallRoot.Find("21"));
        Assert.NotEqual("environment", TiaInstallRoot.Find("20").Source);
    }

    private static string? Existing(string? path, string source) => path != null && Directory.Exists(path) ? path : null;

    private static AssemblyName Identity(string file, string version) => new(Path.GetFileNameWithoutExtension(file)) { Version = new Version(version) };

    private static string ApiDirectory(string install) => Path.Combine(install, "PublicAPI", "V21", "net48");

    private static string CopyCompatibilityApi(string install) => CopyFixture(CompatibilityApi, "2101.0.147.1", install);

    // Copies a compiled fixture after checking it carries the real identity: 21.0.0.0 and the given file version resource.
    private static string CopyFixture(string fixture, string fileVersion, string install)
    {
        Assert.Equal(fileVersion, FileVersionInfo.GetVersionInfo(fixture).FileVersion);
        Assert.Equal(new Version(21, 0, 0, 0), AssemblyName.GetAssemblyName(fixture).Version);
        string api = Directory.CreateDirectory(ApiDirectory(install)).FullName;
        File.Copy(fixture, Path.Combine(api, "Siemens.Engineering.Base.dll"));
        return api;
    }

    // A real assembly with only an identity (no file version resource): what the identity rule reads, without loading it.
    private static string EmitApi(string directory, string name, string version)
    {
        Directory.CreateDirectory(directory);
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = new Version(version) }, typeof(object).Assembly);
        builder.DefineDynamicModule(name);
        builder.Save(Path.Combine(directory, name + ".dll"));
        return directory;
    }
}
