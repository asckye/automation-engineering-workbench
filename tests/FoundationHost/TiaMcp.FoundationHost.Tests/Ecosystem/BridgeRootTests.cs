using System.Diagnostics;
using System.Text.Json.Nodes;
using TiaMcp.Engine.Tests.Shared;
using Xunit;

// The shipped bridges find their package root from their own location: a package carries them at scripts/ecosystem/, a
// checkout under content/scripts/ecosystem/ next to eng/release/package-map.json. The root then locates third_party/.
public sealed class BridgeRootTests : IDisposable
{
    // The delivered decoder runtime carries only traced stdlib imports (no runpy); the bridge runs as its own module.
    private const string Script = "import json,sys\np=sys.argv[1]\nm={'__name__':'bridge','__file__':p}\n" +
        "exec(compile(open(p,encoding='utf-8').read(),p,'exec'),m)\n" +
        "d=sys.modules.get('simaticml_decoder')\n" +
        "print(json.dumps({'root':str(m['ROOT']),'source':str(m.get('SOURCE','')),'decoder':getattr(d,'__file__','') if d else ''}))";
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "bridge root 中文 " + Guid.NewGuid().ToString("N"));
    private static string Repository => TestPaths.RepositoryRoot(AppContext.BaseDirectory);

    private static JsonObject Run(string bridge)
    {
        var start = new ProcessStartInfo(Path.Combine(DecoderRuntimeFixture.Ensure(), "python.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { "-I", "-B", "-X", "utf8", "-c", Script, bridge }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        bool exited = process.WaitForExit(60_000);
        if (!exited) process.Kill(true);
        Assert.True(exited, "The bridge did not load within 60 s.");
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.Result);
        return JsonNode.Parse(output.Result)!.AsObject();
    }

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static void Same(string expected, JsonNode? actual) =>
        Assert.Equal(Full(expected), Full(actual!.GetValue<string>()), StringComparer.OrdinalIgnoreCase);

    // Installs the shipped bridge into a package tree; the decoder package is a stub so the import proves which root was used.
    private string Package(string root, string bridge)
    {
        string target = Path.Combine(root, "scripts", "ecosystem", bridge);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(Repository, "content", "scripts", "ecosystem", bridge), target);
        string decoder = Directory.CreateDirectory(Path.Combine(root, "third_party", "simaticml-decoder", "src", "simaticml_decoder")).FullName;
        File.WriteAllText(Path.Combine(decoder, "__init__.py"), "emit = fold = parse = None\n");
        File.WriteAllText(Path.Combine(decoder, "input_policy.py"), "def read_xml(path):\n    raise ValueError('stub')\n");
        Directory.CreateDirectory(Path.Combine(root, "manifest"));
        File.WriteAllText(Path.Combine(root, "manifest", "package-manifest.json"), "{}");
        return target;
    }

    [Theory]
    [InlineData("plc_tools_bridge.py")]
    [InlineData("simaticml_decode_bridge.py")]
    public void Checkout_bridge_resolves_the_repository_root_from_content(string bridge)
    {
        var result = Run(Path.Combine(Repository, "content", "scripts", "ecosystem", bridge));
        Same(Repository, result["root"]);
        if (bridge == "plc_tools_bridge.py") Same(Path.Combine(Repository, "third_party", "siemens-plc-tools"), result["source"]);
        else Same(Path.Combine(Repository, "third_party", "simaticml-decoder", "src", "simaticml_decoder", "__init__.py"), result["decoder"]);
    }

    [Theory]
    [InlineData("plc_tools_bridge.py", "package")]
    [InlineData("simaticml_decode_bridge.py", "package")]
    // A package unpacked into a folder named content has no package map beside it and keeps its own root.
    [InlineData("plc_tools_bridge.py", "content")]
    public void Installed_bridge_resolves_its_package_root(string bridge, string folder)
    {
        string root = Path.Combine(scratch, folder);
        var result = Run(Package(root, bridge));
        Same(root, result["root"]);
        if (bridge == "plc_tools_bridge.py") Same(Path.Combine(root, "third_party", "siemens-plc-tools"), result["source"]);
        else Same(Path.Combine(root, "third_party", "simaticml-decoder", "src", "simaticml_decoder", "__init__.py"), result["decoder"]);
    }

    public void Dispose() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
}
