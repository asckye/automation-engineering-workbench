using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-5D-2: a namespace is the assembly root plus the folder (N-07), so every source file of TiaMcp.Core.Protocol declares
// TiaMcp.Core.Protocol[.<folders>]. The one declared exception keeps its catalog namespace.
public sealed class CoreProtocolNamespaceSources
{
    private const string ProtocolRoot = "src/Core/Protocol";
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly Regex Namespace = new(@"^\s*namespace\s+([A-Za-z_][\w.]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    // file (relative to src/Core/Protocol) -> namespace it declares instead, with the reason
    private static readonly Dictionary<string, (string Namespace, string Reason)> Allowed = new(StringComparer.Ordinal)
    {
        ["Locations/TiaVersionCatalog.cs"] =
            ("TiaMcp.Versioning", "the release catalog is its own component namespace, used by the installers and the launcher"),
    };

    private static string[] Sources() => Directory.EnumerateFiles(Path.Combine(Root, ProtocolRoot), "*.cs", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(Path.Combine(Root, ProtocolRoot), path).Replace('\\', '/'))
        .Where(path => !path.Split('/').Any(TiaMcp.Tests.Shared.TestPaths.IsOutputFolder)).Order(StringComparer.Ordinal).ToArray();

    private static string[] Declared(string file) => Namespace.Matches(File.ReadAllText(Path.Combine(Root, ProtocolRoot, file)))
        .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();

    private static string Expected(string file)
    {
        var folders = file.Split('/')[..^1];
        return "TiaMcp.Core.Protocol" + string.Concat(folders.Select(folder => "." + folder));
    }

    [Fact]
    public void Every_source_declares_the_assembly_root_plus_its_folder()
    {
        var files = Sources();
        Assert.True(files.Length >= 17, "Expected the Core.Protocol sources, found " + files.Length);
        foreach (var file in files)
        {
            var expected = Allowed.TryGetValue(file, out var exception) ? exception.Namespace : Expected(file);
            Assert.True(Declared(file).SequenceEqual(new[] { expected }),
                ProtocolRoot + "/" + file + " declares [" + string.Join(", ", Declared(file)) + "], expected " + expected);
        }
    }

    [Fact]
    public void The_declared_exceptions_exist_and_differ_from_the_folder_rule()
    {
        var files = Sources();
        foreach (var (file, exception) in Allowed)
        {
            Assert.Contains(file, files);
            Assert.NotEqual(Expected(file), exception.Namespace);
            Assert.False(string.IsNullOrWhiteSpace(exception.Reason), file + " needs a reason");
        }
    }

    [Fact]
    public void No_source_keeps_the_parked_logic_or_shared_namespace()
    {
        foreach (var file in Sources())
            foreach (var declared in Declared(file))
                Assert
                    .False(declared == "TiaMcp.Logic.V4" || declared == "TiaOpenness.Shared" || declared
                        .StartsWith("TiaMcp.Logic.V4.", StringComparison.Ordinal)
                    || declared.StartsWith("TiaOpenness.Shared.", StringComparison.Ordinal), ProtocolRoot + "/" + file + " declares " + declared);
    }
}
