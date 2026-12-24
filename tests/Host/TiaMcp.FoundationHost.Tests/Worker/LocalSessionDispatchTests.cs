using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.FoundationHost;
using TiaMcp.Logic.ModelContextProtocol;
using TiaMcp.Logic.V4;
using TiaMcp.PlcWorker;
using TiaMcp.Tests.Shared;
using Xunit;
using Xunit.Abstractions;

// Issue #54: the product dispatcher (net48 fault fixture) with a multiuser local session bound. The calls are built from the worker's operation
// table, the tool families and the action enums of the released contracts, not from a hand-written list.
public sealed class LocalSessionDispatchTests(ITestOutputHelper output)
{
    private static readonly string[] SessionReleases = { "17", "18", "19", "20", "21", "21.1" };

    private sealed record Call(string Name, string Operation, string Action, JsonObject Arguments);

    private static (string Session, string Reported) Files(string suffix)
        => (@"C:\Sessions\MyProject_LS_1\MyProject_LS_1.als" + suffix, @"C:\Sessions\MyProject_LS_1\LS\MyProject.amc" + suffix);

    private static JsonObject[] Run(string release, string reported, IEnumerable<Call> calls)
        => SafetyLoginFrameworkTests.RunFixture("project-closed", "local-session", new JsonObject { ["release"] = release, ["file"] = reported,
            ["calls"] = new JsonArray(calls.Select(call => (JsonNode)new JsonObject { ["name"] = call.Name, ["arguments"] = call.Arguments.DeepClone() })
                .ToArray()) })["rows"]!.AsArray().Select(row => row!.AsObject()).ToArray();

    private static Dictionary<string, string[]> Actions(string release)
        => JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "manifest", "contracts", "v4", "baseline",
            release + ".json")))!["tools"]!.AsArray().ToDictionary(tool => (string)tool!["name"]!,
                tool => tool!["inputSchema"]?["properties"]?["action"]?["enum"]?.AsArray()
                    .Select(value => (string)value!).ToArray() ?? new[] { "" }, StringComparer.Ordinal);

    // The simulator facade never sees the project, and the crash probes are disabled in a normal session.
    private static string[] Operations(string release) => WorkerOperations.FacadesFor(release)
        .SelectMany(row => row.Names.Select(name => row.Prefix.Length == 0 ? name : row.Prefix + "." + name))
        .Where(name => !WorkerOperations.IsIndependentRuntime(name) && !name.StartsWith("diagnostics.", StringComparison.Ordinal)).ToArray();

    // Every operation as the host sends it when it applies: dryRun=false, confirmed, with the .als file as the expected project.
    // With preview, the same operations flagged as a preview.
    private static List<Call> Inventory(string release, string expected, bool preview = false)
    {
        var calls = new List<Call>();
        void Add(string name, string tool, string action)
        {
            var arguments = new JsonObject { ["dryRun"] = preview, ["confirm"] = true, ["expectedProjectFile"] = expected };
            if (name.Substring(name.IndexOf('.') + 1).StartsWith("Execute", StringComparison.Ordinal))
                arguments["request"] = new JsonObject { ["Operation"] = tool, ["Action"] = action, ["DryRun"] = preview,
                    ["ConfirmPhysicalTarget"] = true };
            else if (action.Length != 0) arguments["action"] = action;
            // The host sends only the request of these facades (FoundationWorkerRequest.WireArguments).
            if (name is "project-lifecycle.ExecuteMultiuserSession" or "project-lifecycle.RetrieveProjectArchive"
                or "project-lifecycle.ExecuteProjectScaffoldPrimitive")
                arguments = new JsonObject { ["request"] = arguments["request"]?.DeepClone() ?? new JsonObject { ["DryRun"] = preview } };
            calls.Add(new(name, tool, action, name == "Disconnect" ? new JsonObject() : arguments));
        }
        var operations = Operations(release);
        var actions = Actions(release);
        foreach (string tool in FamilyToolContract.Families(release).SelectMany(ReleaseToolFamilies.WorkerTools).Where(actions.ContainsKey))
            foreach (string name in FamilyToolContract.WiredOperations(tool, release).Where(name => name != "ReadState" && operations.Contains(name)))
                foreach (string action in actions[tool]) Add(name, tool, action);
        // Root operations, and family operations that only the host itself sends.
        foreach (string name in operations.Except(calls.Select(call => call.Name)).ToArray()) Add(name, "", "");
        return calls;
    }

    // What may run without a preview, decided from the tool classification and not from the rule under test.
    private static bool LeavesTheProjectAlone(Call call)
        => WorkerOperations.IsReadOnly(call.Name) || call.Action.StartsWith("export", StringComparison.Ordinal)
            || call.Action is "selectiveExport" or "read" or "list"
            || call.Name is "Attach" or "Disconnect" or "BindProject" or "ReleaseClosedProject" or "project-lifecycle.EnsureOpennessUserGroup"
            // These refuse a bound session themselves, or concern only what a refused Begin never opened.
            || call.Name is "OpenProject" or "CreateProject" or "CloseProject" or "project-lifecycle.ConnectIsolatedPortal"
                or "engineering-services.DisposeEngineeringTransaction"
            || call.Name == "hardware-devices.HardwareReadCommunicationConnections"
            || call.Name.StartsWith("Export", StringComparison.Ordinal) && call.Operation.Length == 0
            || call.Operation is "GeneratePlcSourceFromBlocks" or "ShowObjectInEditor"
            || call.Name == "project-lifecycle.ExecuteMultiuserSession" && WriteStages.IsReadAction("ManageMultiuserSession", call.Action)
            || call.Operation.StartsWith("Export", StringComparison.Ordinal) || call.Operation.Length != 0
                && ToolMetadata.Find(call.Operation)?.Operation is { } kind && kind is "READ" or "ONLINE";

    [Fact]
    public void No_writing_operation_of_any_release_reaches_native_code_on_a_bound_session()
    {
        foreach (string release in SessionReleases)
        {
            var (session, reported) = Files(TiaRelease.Get(release).ProjectSuffix);
            var calls = Inventory(release, session);
            Assert.Empty(Operations(release).Except(calls.Select(call => call.Name)));
            var rows = Run(release, reported, calls);
            Assert.Equal(calls.Count, rows.Length);
            var wrong = new List<string>();
            int refused = 0;
            foreach (var (call, row) in calls.Zip(rows))
            {
                string label = release + " " + call.Name + " " + call.Operation + " " + call.Action + " " + (string?)row["message"];
                if ((string?)row["condition"] == LocalSessionRules.ReadOnlyCondition)
                {
                    refused++;
                    if ((int)row["calls"]! != 0 || (int)row["probes"]! != 0 || (string?)row["outcome"] != "RejectedBeforeNative") wrong.Add("late: " + label);
                }
                // Only the refusal of an API that the release lacks may come first.
                else if (!LeavesTheProjectAlone(call) && ((int)row["calls"]! != 0 || ((string?)row["message"])?.Contains(" requires ") != true))
                    wrong.Add("not refused: " + label);
            }
            output.WriteLine($"{release}: {calls.Count} calls, {refused} refused");
            foreach (var group in calls.Zip(rows).Where(pair => (string?)pair.Second["condition"] != LocalSessionRules.ReadOnlyCondition)
                .GroupBy(pair => pair.First.Name + " " + pair.First.Operation))
                output.WriteLine("  runs: " + group.Key + " " + string.Join(",", group.Select(pair => pair.First.Action)));
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
    }

    // Writes that the host never sends as a preview, because the native code would run them. PlcArtifactPortSession sends the last five by
    // action, with the actions below; their target reads stay available.
    private static readonly string[] NoPreview = { "CompileDevice", "ConnectOnlinePlc", "DisconnectOnlinePlc", "DisconnectOnlinePlcs", "DownloadPlc",
        "EnsureUnifiedHmiButtonAction", "ImportAlarmClasses", "ImportAlarmTextLists", "ImportHmiConnection", "ImportHmiScreensFromDirectory",
        "ImportHmiTagTablesFromDirectory", "ImportMasterCopyFromGlobalLibrary", "ImportOpcUaInterface", "ImportTechnologyObjectsFromDirectory",
        "SetOpcUaInterfaceEnabled", "SetPlcWatchTableModifyValue", "SetUnifiedHmiButtonEventScriptCode", "SetUnifiedHmiRuntimeState" };
    private static readonly string[] ArtifactWrites = { "BuildAndImportPlcArtifact", "CompileHmiDiagnostics", "ImportPlcTagTablesFromDirectory",
        "RepairAndReimportPlcBlock", "SeedProjectFromReference" };
    private static readonly string[] ArtifactActions = { "importBlock", "importType", "importTagTable", "importBlockDirectory", "compile" };
    // Always sent with DryRun = false too, but their native code has a preview branch that returns before the write.
    private static readonly string[] NativePreview = { "ImportHmiScreen", "ImportHmiTagTable", "ImportPlcBlockDocuments", "ImportPlcBlocksDocuments" };

    // Worker primitives without a preview: the first nine declare no dryRun, the next two refuse it, and the scaffold request has none.
    private static readonly string[] NoPreviewPrimitives = { "hardware-devices.HardwareCreateDevice", "hardware-devices.HardwareCreateCatalogDevice",
        "hardware-devices.HardwareCreateGsdDevice", "hardware-devices.HardwareCreateDeviceFallback",
        "hardware-devices.HardwareLegacySetDeviceItemAttribute", "hardware-devices.HardwareLegacySetCpuCommonSettings",
        "hardware-network.HardwareEnsureSubnet", "hardware-network.HardwareAttachDeviceNodeToSubnet",
        "hardware-network.HardwareProbeConnectDeviceNodesToSubnet", "hardware-addressing.SetHardwareIoAddress", "plc-software.SeedReferenceHmi",
        "project-lifecycle.ExecuteProjectScaffoldPrimitive" };

    [Fact]
    public void The_list_of_primitives_without_a_preview_covers_every_write_facade_that_declares_no_dryRun()
    {
        string native = string.Join("\n", Directory.EnumerateFiles(Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "src", "Openness",
            "Adapters", "Native"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        var writes = SessionReleases.SelectMany(Operations).Distinct().Where(name => !LocalSessionRules.WorkerAllows(name, false, "", "", false)
            && !WorkerOperations.IsReadOnly(name)).ToArray();
        // The request of these two carries its own DryRun, which the native code reads.
        var requests = new[] { "project-lifecycle.ExecuteMultiuserSession", "project-lifecycle.RetrieveProjectArchive" };
        var missing = writes.Where(name =>
        {
            string method = name.Substring(name.IndexOf('.') + 1);
            var declarations = System.Text.RegularExpressions.Regex.Matches(native,
                @"public [^\n;={}]*\b" + method + @"\((?<parameters>[^{;]*?)\)\s*(?:=>|\{)");
            Assert.True(declarations.Count != 0, name);
            return !declarations.Any(declaration => declaration.Groups["parameters"].Value.Contains("bool dryRun"));
        }).Except(requests);
        Assert.Equal(NoPreviewPrimitives.Except(new[] { "hardware-addressing.SetHardwareIoAddress", "plc-software.SeedReferenceHmi" })
            .OrderBy(name => name, StringComparer.Ordinal), missing.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void The_list_of_writes_without_a_preview_is_what_the_host_always_sends_as_applied()
    {
        var applied = new HashSet<string>(StringComparer.Ordinal);
        var flexible = new HashSet<string>(StringComparer.Ordinal);
        string host = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "src", "Host");
        foreach (string file in Directory.EnumerateFiles(host, "*.cs", SearchOption.AllDirectories))
            foreach (System.Text.RegularExpressions.Match request in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file),
                @"new \w+Request\s*\{(?<body>(?>[^{}]+|\{(?<open>)|\}(?<-open>))*)(?(open)(?!))\}"))
            {
                string body = request.Groups["body"].Value;
                var operation = System.Text.RegularExpressions.Regex.Match(body, @"\bOperation\s*=\s*""(?<name>\w+)""");
                var flag = System.Text.RegularExpressions.Regex.Match(body, @"\bDryRun\s*=\s*(?<value>\w+)");
                if (!operation.Success || !flag.Success) continue;
                (flag.Groups["value"].Value == "false" ? applied : flexible).Add(operation.Groups["name"].Value);
            }
        applied.ExceptWith(flexible);
        applied.RemoveWhere(name => name.StartsWith("Export", StringComparison.Ordinal));
        Assert.Equal(NoPreview.Concat(NativePreview).OrderBy(name => name, StringComparer.Ordinal), applied.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void A_write_without_a_preview_is_refused_also_when_it_is_sent_as_a_preview()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string release in SessionReleases)
        {
            var (session, reported) = Files(TiaRelease.Get(release).ProjectSuffix);
            var calls = Inventory(release, session, preview: true);
            foreach (var call in calls.Where(call => ArtifactWrites.Contains(call.Operation)).DistinctBy(call => call.Operation).ToArray())
                foreach (string action in ArtifactActions)
                {
                    var arguments = call.Arguments.DeepClone().AsObject();
                    arguments["request"]!["Action"] = action;
                    calls.Add(new(call.Name, call.Operation, action, arguments));
                }
            foreach (var (call, row) in calls.Zip(Run(release, reported, calls)))
            {
                bool primitive = NoPreviewPrimitives.Contains(call.Name);
                if (!primitive && !NoPreview.Contains(call.Operation) && !ArtifactWrites.Contains(call.Operation)) continue;
                // On a release without the API of the primitive, that refusal comes first.
                if (primitive && (int)row["calls"]! == 0 && ((string?)row["message"])?.Contains(" requires ") == true) continue;
                seen.Add(primitive ? call.Name : call.Operation);
                Assert.Equal($"{release} {call.Name} {call.Operation} {call.Action}: {LocalSessionRules.ReadOnlyCondition} 0 0",
                    $"{release} {call.Name} {call.Operation} {call.Action}: {(string?)row["condition"]} {row["calls"]} {row["probes"]}");
            }
        }
        Assert.Equal(NoPreview.Concat(ArtifactWrites).Concat(NoPreviewPrimitives).OrderBy(name => name, StringComparer.Ordinal),
            seen.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void Reads_previews_and_the_seven_exports_run_on_a_bound_session()
    {
        var (session, reported) = Files("21");
        var exports = new[] { "ExportBlocks", "ExportTypes", "ExportTagTables", "ExportBlocksAsDocuments", "ExportAsDocuments", "ExportPlcWatchTable",
            "ExportTechnologyObject" };
        var calls = new List<Call>();
        foreach (string name in exports)
        {
            calls.Add(new(name, "", "", new JsonObject { ["dryRun"] = true }));
            foreach (string expected in new[] { session, reported })
                calls.Add(new(name, "", "", new JsonObject { ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = expected }));
        }
        calls.Add(new("ReadBlocks", "", "", new JsonObject()));
        calls.Add(new("ImportBlocks", "", "", new JsonObject { ["dryRun"] = true }));
        Assert.All(Run("21", reported, calls), row => { Assert.Null(row["message"]); Assert.Equal(1, (int?)row["calls"]); });
        var other = Run("21", reported, new[] { new Call("ExportBlocks", "", "", new JsonObject { ["dryRun"] = false, ["confirm"] = true,
            ["expectedProjectFile"] = session.Replace("LS_1", "LS_2") }) }).Single();
        Assert.Equal(0, (int?)other["calls"]);
        Assert.Contains("does not match", (string?)other["message"]);
    }

    [Fact]
    public void The_refusal_gives_the_reason_and_says_that_the_session_stays_bound()
    {
        var (session, reported) = Files("21");
        var commit = new Call("project-lifecycle.ExecuteMultiuserSession", "", "commit",
            new JsonObject { ["request"] = new JsonObject { ["Action"] = "commit", ["DryRun"] = false } });
        var save = new Call("SaveProject", "", "", new JsonObject { ["dryRun"] = false, ["confirm"] = true, ["expectedProjectFile"] = session });
        var rows = Run("21", reported, new[] { commit, save });
        Assert.All(rows, row => {
            Assert.Contains("multiuser local session", (string?)row["message"]);
            Assert.Contains("The session stays bound, so you can go on reading and exporting.", (string?)row["message"]);
            Assert.Equal(LocalSessionRules.ReadOnlyCondition, (string?)row["condition"]);
        });
        // A V21 session in V21.1 keeps the reason of the older file version.
        Assert.Equal("project-version-required", (string?)Run("21.1", reported, new[] { save }).Single()["condition"]);
    }
}
