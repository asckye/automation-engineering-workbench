using System.Text.RegularExpressions;
using TiaMcp.BuildCommon;
using Xunit;

namespace TiaMcp.SourceContracts.Tests;

// ARCH-6B-1/6B-2: product namespaces are TiaMcp.<home>[.<old suffix>] (ARCH-6B §3, N-07). What may keep a historical name, and why:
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
            ("TiaMcpServer.ModelContextProtocol", ["InvocationJournal"], "D-B0 weaver constant (the InvocationJournal part has its own block)"),
        ["src/Adapters.Contracts/Legacy/PortalException.cs"] =
            ("TiaMcpServer.Siemens", ["PortalException"], "D-B1: the full name is MCP error text (response-bytes-v20/v21.txt)"),
    };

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
    public void Only_the_kept_types_declare_a_historical_namespace()
    {
        var offenders = new List<string>();
        foreach (var file in Sources("*.cs"))
            foreach (var (ns, types) in Blocks(File.ReadAllText(Path.Combine(Root, file))).Where(block => Historical(block.Namespace)))
            {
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

    // ARCH-6B-2 (Engine/Ported half): the historical type, file and member names. An identifier that keeps the word is listed with the
    // files that may use it and why; the second list is what 6B-3 (adapter, contract and workbench names) still has to rename.
    private static readonly Regex HistoricalIdentifier = new(@"\b(?:I?Engine(?:Worker|Reply)\w*|Engine[A-Z]\w*|Ported\w*)\b", RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, (string[] Files, string Reason)> KeptIdentifiers = new(StringComparer.Ordinal)
    {
        ["EngineWorker"] = (["src/Logic/CliOptions.cs", "src/Logic/CliOptions.Parse.cs"],
            "CliOptions.EngineWorker is the parsed `--engine-worker` flag; the member keeps the spelling of the CLI option it carries"),
        ["EngineServices"] = (["src/Host/Pipeline/McpServer.Batch.cs", "src/Host/Pipeline/McpServer.Maintenance.cs", "src/Host/Pipeline/ToolDispatchLanes.cs",
                "src/ToolPipeline/ModelContextProtocol/Tools/McpServer.SerializedCalls.cs"],
            "the frozen enginefixture oracle (tests/TestFixtures/TiaMcp.Offline.Fixtures/Oracle/EngineServices.cs, oracle-sources.json) declares it; "
            + "the product build compiles these uses out (#if !TIA_ENGINE_HOST)"),
        ["EngineRouter"] = (["src/Host/Pipeline/McpServer.ToolBridge.cs"],
            "the frozen enginefixture oracle (Oracle/Siemens/EngineRouter.cs) declares it; compiled out of the product build (#if !TIA_ENGINE_HOST)"),
    };

    // Pending until 6B-3 renames the workbench types (EngineToolResult -> HostToolResult, EngineResultText -> ToolResultText) and the
    // string catalogue member; this list only shrinks.
    private static readonly Dictionary<string, string[]> PendingWorkbenchIdentifiers = new(StringComparer.Ordinal)
    {
        ["EngineToolResult"] = ["src/Workbench/Core/EngineToolResult.cs", "src/Workbench/Core/CallJournalReader.cs",
            "src/Workbench/App/Localization/EngineResultText.cs",
            "src/Workbench/App/Services/CallJournalService.cs", "src/Workbench/App/Services/McpSessionClient.cs"],
        ["EngineResultText"] = ["src/Workbench/App/Localization/EngineResultText.cs", "src/Workbench/App/Pages/Collaboration/CallRow.cs",
            "src/Workbench/App/Services/McpProjectClient.cs"],
        ["EngineCatalogue"] = ["src/Workbench/App/Localization/Strings.Engine.cs", "src/Workbench/App/Localization/Strings.cs"],
    };

    private static readonly string[] PendingWorkbenchFiles =
        ["src/Workbench/App/Localization/EngineResultText.cs", "src/Workbench/Core/EngineToolResult.cs"];

    // Source text without comments, string and character literals (interpolation holes included; identifiers in them are not declarations).
    internal static string Code(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            char c = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/') { while (i < text.Length && text[i] != '\n') i++; }
            else if (c == '/' && next == '*') { var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2; result.Append(' '); }
            else if (c == '"' && text.AsSpan(i).StartsWith("\"\"\"", StringComparison.Ordinal))
            {
                var quotes = 0; while (i + quotes < text.Length && text[i + quotes] == '"') quotes++;
                var end = text.IndexOf(new string('"', quotes), i + quotes, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + quotes; result.Append(' ');
            }
            else if (c == '"' || (c is '@' or '$' && IsStringStart(text, i)))
            {
                var verbatim = false; var j = i;
                while (text[j] != '"') { if (text[j] == '@') verbatim = true; j++; }
                for (j++; j < text.Length; j++)
                {
                    if (verbatim && text[j] == '"' && j + 1 < text.Length && text[j + 1] == '"') j++;
                    else if (!verbatim && text[j] == '\\') j++;
                    else if (text[j] == '"') break;
                    else if (!verbatim && text[j] == '\n') break;
                }
                i = Math.Min(j + 1, text.Length); result.Append(' ');
            }
            else if (c == '\'' && i + 2 < text.Length
                && (text[i + 1] != '\\' ? text[i + 2] == '\'' : text.IndexOf('\'', i + 2) is var close and > 0 && close - i <= 12))
            {
                i = text[i + 1] != '\\' ? i + 3 : text.IndexOf('\'', i + 2) + 1; result.Append(' ');
            }
            else { result.Append(c); i++; }
        }
        return result.ToString();
    }

    private static bool IsStringStart(string text, int i)
    {
        var j = i;
        while (j < text.Length && text[j] is '@' or '$') j++;
        return j < text.Length && text[j] == '"' && j - i <= 2;
    }

    private static IEnumerable<(string File, string Identifier)> HistoricalIdentifiers() =>
        Sources("*.cs").SelectMany(file => HistoricalIdentifier.Matches(Code(File.ReadAllText(Path.Combine(Root, file))))
            .Select(match => (file, match.Value)));

    [Fact]
    public void No_source_identifier_carries_a_retired_Engine_or_Ported_name()
    {
        var offenders = HistoricalIdentifiers().Where(use =>
                !(KeptIdentifiers.TryGetValue(use.Identifier, out var kept) && kept.Files.Contains(use.File))
                && !(PendingWorkbenchIdentifiers.TryGetValue(use.Identifier, out var pending) && pending.Contains(use.File)))
            .Select(use => use.File + ": " + use.Identifier).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.True(offenders.Length == 0, "Engine/Ported identifiers outside the keep list:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_kept_Engine_identifiers_are_still_used_where_they_are_listed()
    {
        var uses = HistoricalIdentifiers().ToLookup(use => use.Identifier, use => use.File);
        foreach (var (identifier, kept) in KeptIdentifiers)
        {
            Assert.False(string.IsNullOrWhiteSpace(kept.Reason), identifier + " needs a reason");
            Assert.All(kept.Files, file => Assert.Contains(file, uses[identifier]));
        }
        foreach (var (identifier, files) in PendingWorkbenchIdentifiers) Assert.All(files, file => Assert.Contains(file, uses[identifier]));
    }

    [Fact]
    public void No_source_file_is_named_after_a_retired_Engine_or_Ported_name()
    {
        var offenders = Sources("*").Where(file => Regex.IsMatch(Path.GetFileName(file), @"\A(?:I?Engine(?:Worker|Reply)|Engine[A-Z]|Ported)"))
            .Except(PendingWorkbenchFiles).ToArray();
        Assert.True(offenders.Length == 0, "Files named after retired Engine/Ported names:\n" + string.Join("\n", offenders));
        Assert.All(PendingWorkbenchFiles, file => Assert.True(File.Exists(Path.Combine(Root, file)), file));
    }

    [Theory]
    [InlineData("src/ToolPipeline/ToolHostPipeline.cs", "ToolHostPipeline")]
    [InlineData("src/ToolPipeline/ToolHostPipeline.cs", "HostConfiguration")]
    [InlineData("src/ToolPipeline/ToolHostPipeline.cs", "HostSessionContext")]
    [InlineData("src/ToolPipeline/ToolHostPipeline.cs", "IHostWorker")]
    [InlineData("src/ToolPipeline/ToolHostPipeline.cs", "IHostWorkerProgress")]
    [InlineData("src/ToolPipeline/ToolHostPipeline.cs", "HostWorkerReply")]
    [InlineData("src/FoundationHost/FamilyToolContract.cs", "FamilyToolContract")]
    [InlineData("src/FoundationHost/FamilyToolContract.cs", "FamilyServices")]
    [InlineData("src/Host/Pipeline/FamilyToolDeclarations.cs", "FamilyToolDeclarations")]
    [InlineData("src/Adapters.Contracts/Releases/ReleaseToolFamilies.cs", "ReleaseToolFamilies")]
    [InlineData("eng/common/TiaMcp.BuildCommon/ReleaseToolFamilies.cs", "ReleaseToolFamilies")]
    [InlineData("eng/common/TiaMcp.BuildCommon/AdapterSourceList.cs", "AdapterSourceList")]
    [InlineData("src/FoundationHost/SharedReleaseHost.cs", "SharedReleaseHost")]
    public void The_renamed_files_declare_the_types_they_are_named_after(string file, string type)
    {
        var source = Code(File.ReadAllText(Path.Combine(Root, file)));
        Assert.Matches(@"\b(?:class|record|interface|struct)\s+" + type + @"\b", source);
    }

    [Theory]
    [InlineData("src/FoundationHost/TestVisibility.cs")]
    [InlineData("src/Logic/HostVisibility.cs")]
    public void The_visibility_files_keep_their_InternalsVisibleTo_lists(string file) =>
        Assert.Contains("InternalsVisibleTo", File.ReadAllText(Path.Combine(Root, file)), StringComparison.Ordinal);
}
