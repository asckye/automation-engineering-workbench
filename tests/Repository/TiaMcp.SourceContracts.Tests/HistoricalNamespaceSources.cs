using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6B-1: product namespaces are TiaMcp.<home>[.<old suffix>] (ARCH-6B §3, N-07). What may keep a historical name, and why:
// the native-call weaver looks up InvocationJournal and NativeCallDiagnostics by full name (D-B0, eng/native-call-weaver is a red line);
// PortalException's full name reaches MCP error text (D-B1, harness goldens); runtime data strings (COMMON §2) are not namespaces.
public sealed class HistoricalNamespaceSources
{
    private static readonly string Root = Repository.FindRoot(AppContext.BaseDirectory);
    private static readonly Regex Namespace = new(@"^[ \t]*namespace[ \t]+([A-Za-z_][\w.]*)[ \t]*([;{]?)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex TypeDeclaration = new(@"\b(?:class|struct|enum|interface|record)\s+([A-Za-z_]\w*)", RegexOptions.CultureInvariant);

    // file -> (historical namespace, the only types it may declare there, reason)
    private static readonly Dictionary<string, (string Namespace, string[] Types, string Reason)> Allowed = new(StringComparer.Ordinal)
    {
        ["src/Adapters/Diagnostics/InvocationJournal.cs"] = ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant"),
        ["src/Adapters/Diagnostics/NativeCallDiagnostics.cs"] = ("TiaMcpServer.ModelContextProtocol", ["NativeCallDiagnostics"], "D-B0 weaver constant"),
        ["src/Adapters/Diagnostics/NativeCallDiagnostics.Journal.cs"] =
            ("TiaMcpServer.ModelContextProtocol", ["NativeCallDiagnostics"], "D-B0 weaver constant"),
        ["src/Shared/InvocationJournal.cs"] = ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant"),
        ["src/ToolPipeline/ModelContextProtocol/InvocationJournal.cs"] =
            ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant"),
        ["src/ToolPipeline/ModelContextProtocol/Tools/McpServer.SerializedCalls.cs"] =
            ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant (6B-1b gives the InvocationJournal part its own block)"),
        ["src/Adapters.Contracts/Legacy/PortalException.cs"] =
            ("TiaMcpServer.Siemens", ["PortalException"], "D-B1: the full name is MCP error text (response-bytes-v20/v21.txt)"),
    };

    // Homes that ARCH-6B-1b renames; this list only shrinks and 6B-1b empties it.
    private static readonly string[] PendingHomes = ["src/Host/", "src/ToolPipeline/"];

    // Data strings that contain a historical word (ARCH-6-COMMON §2): AppDomain slots, legacy process names, the workbench User-Agent.
    private static readonly string[] DataStrings =
    [
        "\"TiaOpenness.Shared.BundleLayout.v4\"", "\"TiaOpenness.Shared.DataLocations.v1\"", "\"TiaOpenness.Shared.DataLocations.host\"",
        "\"TiaOpenness.Shared.DataLocations.logFailures\"", "{ \"TiaOpenness\", \"TiaMcpServer\", \"TiaMcpConfigurator\" }", "\"TiaMcpConfigurator/\"",
    ];

    private static string[] Sources(params string[] patterns) => patterns.SelectMany(pattern =>
            Directory.EnumerateFiles(Path.Combine(Root, "src"), pattern, SearchOption.AllDirectories))
        .Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))
        .Where(path => !path.Split('/').Any(part => part is "bin" or "obj")).Order(StringComparer.Ordinal).ToArray();

    private static bool Historical(string name) => Regex.IsMatch(name, @"\A(?:TiaMcpServer|TiaMcpConfigurator|TiaOpenness\.Shared)(?:\.|\z)");

    // (namespace, top-level type names) of every namespace declaration; nested types are not listed.
    private static List<(string Namespace, List<string> Types)> Blocks(string text)
    {
        text = Regex.Replace(text, @"//[^\n]*", "");
        var blocks = new List<(string, List<string>)>();
        var matches = Namespace.Matches(text).ToArray();
        for (var i = 0; i < matches.Length; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = matches[i].Groups[2].Value == ";" ? text.Length : i + 1 < matches.Length ? matches[i + 1].Index : text.Length;
            var body = text[start..end];
            var open = matches[i].Groups[2].Value == ";" ? -1 : body.IndexOf('{');
            var depth = new int[body.Length + 1];
            for (int p = open + 1, d = 0; p < body.Length; p++)
            {
                depth[p] = d;
                if (body[p] == '{') d++;
                else if (body[p] == '}') d--;
            }
            var close = Enumerable.Range(open + 1, Math.Max(0, body.Length - open - 1)).FirstOrDefault(p => body[p] == '}' && depth[p] == 0, body.Length);
            var types = TypeDeclaration.Matches(body).Where(type => type.Index > open && type.Index < close && depth[type.Index] == 0)
                .Select(type => type.Groups[1].Value).ToList();
            blocks.Add((matches[i].Groups[1].Value, types));
        }
        return blocks;
    }

    [Fact]
    public void Only_the_kept_types_and_the_pending_homes_declare_a_historical_namespace()
    {
        var offenders = new List<string>();
        foreach (var file in Sources("*.cs"))
            foreach (var (ns, types) in Blocks(File.ReadAllText(Path.Combine(Root, file))).Where(block => Historical(block.Namespace)))
            {
                if (PendingHomes.Any(home => file.StartsWith(home, StringComparison.Ordinal))) continue;
                if (Allowed.TryGetValue(file, out var allowed) && allowed.Namespace == ns && types.All(allowed.Types.Contains)) continue;
                offenders.Add(file + " declares " + ns + " { " + string.Join(", ", types) + " }");
            }
        Assert.True(offenders.Count == 0, "Historical namespaces outside the keep list:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_kept_files_exist_and_still_declare_their_kept_types()
    {
        foreach (var (file, allowed) in Allowed)
        {
            var path = Path.Combine(Root, file);
            Assert.True(File.Exists(path), file);
            Assert.False(string.IsNullOrWhiteSpace(allowed.Reason), file + " needs a reason");
            var declared = Blocks(File.ReadAllText(path)).Where(block => block.Namespace == allowed.Namespace).SelectMany(block => block.Types).ToArray();
            foreach (var type in allowed.Types) Assert.Contains(type, declared);
            if (!PendingHomes.Any(home => file.StartsWith(home, StringComparison.Ordinal)))
                Assert.All(declared, type => Assert.Contains(type, allowed.Types));
        }
    }

    [Fact]
    public void The_weaver_still_names_the_kept_diagnostics_types()
    {
        var weaver = File.ReadAllText(Path.Combine(Root, "eng/native-call-weaver/Weaver.cs"));
        Assert.Contains("\"TiaMcpServer.ModelContextProtocol.NativeCallDiagnostics\"", weaver);
        Assert.Contains("\"TiaMcpServer.ModelContextProtocol.InvocationJournal\"", weaver);
    }

    [Fact]
    public void Portal_failure_text_keeps_the_exception_full_name()
    {
        foreach (var release in new[] { "v20", "v21" })
        {
            var golden = File.ReadAllText(Path.Combine(Root, "tests/FoundationHost/TiaMcp.Engine.Harness/Golden/response-bytes-" + release + ".txt"));
            Assert.Contains("\"error\":\"TiaMcpServer.Siemens.PortalException: synthetic portal failure\"", golden);
        }
        var source = File.ReadAllText(Path.Combine(Root, "src/Adapters.Contracts/Legacy/PortalException.cs"));
        Assert.Contains(Blocks(source), block => block.Namespace == "TiaMcpServer.Siemens" && block.Types.SequenceEqual(["PortalException"]));
    }

    [Fact]
    public void Retired_roots_appear_in_product_sources_only_as_data_strings()
    {
        var offenders = new List<string>();
        foreach (var file in Sources("*.cs", "*.xaml", "*.csproj", "*.props", "*.targets"))
        {
            var lines = File.ReadAllLines(Path.Combine(Root, file));
            for (var i = 0; i < lines.Length; i++)
            {
                var line = DataStrings.Aggregate(lines[i], (text, data) => text.Replace(data, "", StringComparison.Ordinal));
                if (Regex.IsMatch(line, @"\bTiaMcpConfigurator\b|\bTiaOpenness\.Shared\b")) offenders.Add(file + ":" + (i + 1) + ": " + lines[i].Trim());
            }
        }
        Assert.True(offenders.Count == 0, "TiaMcpConfigurator / TiaOpenness.Shared outside the listed data strings:\n" + string.Join("\n", offenders));
    }
}
