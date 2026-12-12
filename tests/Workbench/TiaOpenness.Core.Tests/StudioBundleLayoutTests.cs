using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Versioning;
using TiaMcp.Core.Protocol.Locations;
using Xunit;

namespace TiaOpenness.Core.Tests;

public sealed class StudioBundleLayoutTests : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "studio core 中文 " + Guid.NewGuid().ToString("N"));
    private static string At(string root, string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
    private static void Put(string root, string path)
    {
        string file = At(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "fixture");
    }

    public static IEnumerable<object[]> Anchors()
    {
        yield return new object[] { "" };
        yield return new object[] { "runtime/studio" };
        foreach (var configuration in new[] { "release", "debug" })
            yield return new object[] { "artifacts/bin/TiaOpenness.Gui/" + configuration };
        foreach (var harness in new[] { "TiaOpenness.Core.Tests", "TiaOpenness.Gui.Tests", "TiaOpenness.Configuration.Tests" })
            yield return new object[] { "artifacts/bin/" + harness + "/debug" };
    }

    public static IEnumerable<object[]> RetiredBridgeAnchors()
    {
        yield return new object[] { "runtime/studio/bridge" };
        foreach (var configuration in new[] { "Release", "Debug" })
        foreach (var variant in new[] { "", "shared-adapter/" })
        {
            yield return new object[] { "src/Workbench/App/bin/" + configuration + "/" + variant + "net10.0-windows/bridge" };
            yield return new object[] { "src/Studio/Bridge/bin/" + configuration + "/" + variant + "net48" };
        }
        foreach (var configuration in new[] { "Release", "Debug" })
            yield return new object[] { "src/Workbench/App/bin/" + configuration + "/shared-adapter/net10.0-windows" };
        foreach (var harness in new[] { "TiaOpenness.Core.Tests", "TiaOpenness.Gui.Tests", "TiaOpenness.Configuration.Tests" })
        foreach (var configuration in new[] { "Release", "Debug" })
        {
            yield return new object[] { "tests/Workbench/" + harness + "/bin/" + configuration + "/net10.0-windows/bridge" };
            yield return new object[] { "tests/Workbench/" + harness + "/bin/" + configuration + "/shared-adapter/net10.0-windows" };
        }
    }

    [Theory]
    [MemberData(nameof(Anchors))]
    public void Formal_anchors_select_the_bundle_without_cwd_or_ancestor_probes(string anchor)
    {
        Put(scratch, "manifest/package-manifest.json");
        string output = Directory.CreateDirectory(At(scratch, anchor)).FullName;
        foreach (string suffix in new[] { "", "\\", "/" })
            Assert.Equal(scratch, BundleLayout.ResolveWorkbenchRoot(output + suffix, null!, null!));
        string unknown = Directory.CreateDirectory(At(scratch, "arbitrary/bin/Release/net48")).FullName;
        Assert.Null(BundleLayout.ResolveWorkbenchRoot(unknown, null!, null!));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void Workbench_uses_cli_then_environment_then_anchor(int inputs)
    {
        string anchor = At(scratch, "anchor"), cli = At(scratch, "CLI 中文"), env = At(scratch, "environment");
        Directory.CreateDirectory(anchor);
        if ((inputs & 1) != 0) Put(anchor, "manifest/package-manifest.json");
        if ((inputs & 2) != 0) Put(env, "manifest/package-manifest.json");
        if ((inputs & 4) != 0) Put(cli, "manifest/package-manifest.json");
        string? expected = (inputs & 4) != 0 ? cli : (inputs & 2) != 0 ? env : (inputs & 1) != 0 ? anchor : null;
        Assert.Equal(expected, BundleLayout.ResolveWorkbenchRoot(anchor, (inputs & 4) != 0 ? cli : null!, (inputs & 2) != 0 ? env : null!));
        Assert.Throws<ArgumentException>(() => BundleLayout.ResolveWorkbenchRoot(anchor, "relative", env));
        Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.ResolveWorkbenchRoot(anchor, At(scratch, "bad"), env));
        Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.ResolveWorkbenchRoot(anchor, null!, At(scratch, "bad")));
    }

    [Theory]
    [MemberData(nameof(Anchors))]
    public void Products_and_engines_have_one_path_per_selected_layout(string anchor)
    {
        Put(scratch, "manifest/package-manifest.json");
        string output = Directory.CreateDirectory(At(scratch, anchor)).FullName;
        foreach (var release in TiaVersionCatalog.Runnable)
        {
            var product = BundleLayout.GetProduct(release.Key);
            Assert.Equal("v" + release.Key, product.RuntimeDirectory);
            Assert.Equal("TiaMcp.FoundationHost.exe", product.Executable);
            Assert.Equal("--release-key", product.VersionOption);
            string configuration = anchor.EndsWith("/debug", StringComparison.Ordinal) ? "debug" : "release";
            string expectedEngine = anchor.StartsWith("artifacts/bin/", StringComparison.Ordinal)
                ? At(scratch, "artifacts/bin/TiaMcp.FoundationHost/" + configuration + "/" + product.Executable)
                : At(scratch, "runtime/v" + release.Key + "/" + product.Executable);
            Assert.Equal(expectedEngine, BundleLayout.WorkbenchHostPath(scratch, release.Key, output));
            Assert.Equal(At(scratch, "runtime/v" + release.Key + "/worker/" + product.WorkerExecutable), BundleLayout.WorkerPath(scratch, release.Key));
        }
        Assert.Throws<ArgumentException>(() => BundleLayout.GetProduct("15"));
    }

    [Theory]
    [MemberData(nameof(RetiredBridgeAnchors))]
    public void Retired_bridge_and_shared_adapter_outputs_are_not_anchors(string anchor)
    {
        Put(scratch, "manifest/package-manifest.json");
        string output = Directory.CreateDirectory(At(scratch, anchor)).FullName;
        foreach (string suffix in new[] { "", "\\", "/" })
        {
            Assert.Null(BundleLayout.ResolveRoot(output + suffix, null!, null!));
            Assert.Null(BundleLayout.ResolveWorkbenchRoot(output + suffix, null!, null!));
        }
    }

    [Fact]
    public void Bundle_layout_has_no_bridge_members()
    {
        var names = typeof(BundleLayout).GetMembers().Select(member => member.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var retired in new[] { "WorkbenchBridgePath", "RequireWorkbenchBridge", "WorkbenchAdapterPath", "StudioBridgeExecutable" })
            Assert.DoesNotContain(retired, names);
    }

    [Fact]
    public void Unwritable_bundle_data_keeps_user_directory_fallback()
    {
        Put(scratch, "manifest/package-manifest.json");
        Put(scratch, "data"); // deterministic IO refusal, without changing the user's ACLs
        string local = At(scratch, "user");
        const string selectionKey = "TiaOpenness.Shared.BundleLayout.v4";
        var previous = AppDomain.CurrentDomain.GetData(selectionKey);
        try
        {
            AppDomain.CurrentDomain.SetData(selectionKey, scratch);
            var data = DataLocations.Resolve(scratch, null!, local, scratch);
            Assert.Null(data.Root);
            Assert.Equal(Path.Combine(local, "TiaPortalMcp"), data.ConfigDirectory);
            Assert.Equal(Path.Combine(local, "TiaOpennessStudio", "ui.settings"), data.UiFilePath);
        }
        finally { AppDomain.CurrentDomain.SetData(selectionKey, previous); }
    }

    public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
}
