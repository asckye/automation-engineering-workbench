using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

internal static class DomainShapeChecks
{
    internal static void Run(Assembly server, Action<bool, string> check)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        RunHostDomains(server, check);
        // TiaMcp.Runtime is the net10 host's protocol assembly; its ownership rows run in the net10 helper.
        RunHostChecks(server, check, "--runtime-assembly-shape", null);
        foreach (var name in new[] { "S7LiveReader", "OpcUaLiveReader", "S7WebApiChannel", "UnifiedOpenPipeChannel" })
            check(server.GetType("TiaMcp.OnlineChannels.Runtime." + name) == null, name + " is not compiled into the worker");
        var simulationAssembly = Assembly.LoadFrom(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(server.Location)!, "TiaMcp.PlcSimAdvanced.dll"));
        check(server.GetType("TiaMcp.OnlineChannels.Runtime.PlcSimAdvancedChannel") == null
            && simulationAssembly.GetType("TiaMcp.OnlineChannels.Runtime.PlcSimAdvancedChannel") != null,
            "PlcSimAdvancedChannel belongs to the worker's net48 protocol assembly");
        var simulation = simulationAssembly.GetType("TiaMcp.PlcWorker.Runtime.PlcSimAdvancedAdapter", true)!;
        foreach (var member in new[] {
                "ReadPlcSimAdvancedInstances", "ManagePlcSimAdvancedInstance", "ReadPlcSimAdvancedTags", "WritePlcSimAdvancedTags",
                    "RunPlcSimAdvancedTestScenario"
            })
            check(simulation.GetMethod(member) != null, "net48 PLCSIM Advanced adapter retains " + member);
        var surface = EngineSurface.ForAdapter(server);
        var vci = surface.Adapter!.GetType("TiaMcp.Adapters.Native.Vci.VersionControlAdapter", true)!;
        var constructor = vci.GetConstructors(all).Single();
        var projectType = constructor.GetParameters()[0].ParameterType.GetGenericArguments()[0];
        var noProject = System.Linq.Expressions.Expression.Lambda(constructor.GetParameters()[0].ParameterType,
            System.Linq.Expressions.Expression.Constant(null, projectType)).Compile();
        var first = constructor.Invoke(new object[] { noProject });
        var second = constructor.Invoke(new object[] { noProject });
        foreach (var name in new[] { "_vciOwnerProject", "_vciCached", "_vciKeepAlive" })
            check(vci.GetField(name, all) is FieldInfo field && !field.IsStatic,
                "VCI state belongs to the adapter instance: " + name);
        var rootsField = vci.GetField("_vciKeepAlive", all)!;
        var roots = (System.Collections.IList)rootsField.GetValue(first)!;
        var otherRoots = (System.Collections.IList)rootsField.GetValue(second)!;
        var owner = vci.GetField("_vciOwnerProject", all)!;
        var sentinel = new object();
        roots.Add(sentinel); owner.SetValue(first, sentinel);
        check(!ReferenceEquals(roots, otherRoots) && otherRoots.Count == 0, "VCI services do not share retained proxies");
        try
        {
            vci.GetMethod("RequireVci", all)!.Invoke(first, null);
            check(false, "Disconnected VCI service refuses acquisition");
        }
        catch (TargetInvocationException ex)
        {
            check(ex.InnerException?.GetType().Name == "PortalException"
                && ex.InnerException.GetType().GetProperty("Code")!.GetValue(ex.InnerException)?.ToString() == "InvalidState"
                && ex.InnerException.Message ==
                "No project is open. Call ConnectPortal, then AttachOpenProject / OpenProject first.",
                "Disconnected VCI acquisition retains its message and exposes a typed precondition");
        }
        check(roots.Count == 0 && owner.GetValue(first) == null && vci.GetField("_vciCached", all)!.GetValue(first) == null,
            "Disconnected VCI acquisition clears the cached owner and retained proxies");
        check(EngineSurface.PortedTools(server, "21").Contains("CompileHmiDiagnostics"), "HMI compile is owned by the Foundation port");
    }

    internal static void RunHost(Assembly server, Action<bool, string> check, string release)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var runtime = Program.LoadSibling(server, "TiaMcp.Runtime");
        check(server.GetType("TiaMcp.Shared.Runtime.EnvironmentDoctor") != null && runtime.GetType("TiaMcp.Shared.Runtime.EnvironmentDoctor") == null,
            "EnvironmentDoctor stays in TiaMcp.ToolPipeline");
        foreach (var domain in new[] { (Name: "PlcCausalTrace", Count: 2), (Name: "PlcSimAdvanced", Count: 5) })
        {
            var tools = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + domain.Name + "Tools", true)!;
            check(tools.IsSealed && !typeof(IDisposable).IsAssignableFrom(tools), domain.Name + " tools are sealed and non-disposable");
            var methods = tools.GetMethods(all).Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray();
            check(methods.Length == domain.Count, domain.Name + " runtime tool count");
            foreach (var method in methods)
            {
                check(server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol.McpServer", true)!.GetMethod(method.Name, all) == null,
                    method.Name + " has no CLI caller or static forwarder");
            }
            if (domain.Name == "PlcCausalTrace")
                check(tools.GetConstructors().Single().GetParameters().Single().ParameterType.Name == "PlcOrganisationPortService",
                    "Causal tracing uses the shared PLC organisation port");
        }
        var domains = new[] {
            (Name: "TestSuite", Count: 4), (Name: "V20Options", Count: 5),
            (Name: "OptionalEngineering", Count: 2), (Name: "SpecializedExchange", Count: 1),
            (Name: "SoftwareUnitDeep", Count: 1),
            (Name: "Dcc", Count: 8), (Name: "Teamcenter", Count: 3), (Name: "Startdrive", Count: 11),
            (Name: "Library", Count: 14), (Name: "VersionControl", Count: 5), (Name: "Sivarc", Count: 9), (Name: "OnlineDownload", Count: 12)
        };
        foreach (var domain in domains)
        {
            bool optionalPort = domain.Name is "TestSuite" or "V20Options";
            var serviceName = domain.Name switch {
                "TestSuite" => "TiaMcp.Shared.TestSuitePortService",
                "V20Options" => "TiaMcp.Shared.OptionalProductsPortService",
                _ => "TiaMcp.ToolPipeline.Siemens.Services." + domain.Name
                    + (domain.Name is "Library" or "VersionControl" or "Teamcenter" ? "PortService" : "Service") };
            var service = server.GetType(serviceName, true)!;
            var tools = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + domain.Name + "Tools", true)!;
            foreach (var type in new[] { service, tools })
                check(type.IsSealed && !type.GetInterfaces().Any(item => item.Name == "IDisposable" || item.Name == "IAsyncDisposable"),
                    type.FullName + " is sealed and non-disposable");
            var methods = tools.GetMethods(all).Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray();
            check(methods.Length == domain.Count, domain.Name + " tool count");
            if (service.BaseType?.Name == "PlcB5PortService")
            {
                continue;
            }
            foreach (var tool in methods)
            {
                var name = tool.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
                var facade = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol.McpServer", true)!;
                if (optionalPort && !(bool)Program.FindReferencedType(server, "TiaMcp.Adapters.Contracts.ReleaseToolFamilies")
                    .GetMethod("Available")!.Invoke(null, new object[] { release, name })!)
                {
                    var withheldMethod = service.GetMethod(name, all)!;
                    bool callsPort = EngineSurface.MethodFamily(tool)
                        .Where(callback => callback.Name.StartsWith("<" + tool.Name + ">", StringComparison.Ordinal))
                        .Any(callback => { var body = callback.GetMethodBody()!.GetILAsByteArray()!;
                            return Enumerable.Range(0, Math.Max(0, body.Length - 4)).Any(index =>
                                (body[index] == 0x28 || body[index] == 0x6f) && BitConverter.ToInt32(body, index + 1) == withheldMethod.MetadataToken); });
                    EngineSurface.CheckIl(check, callsPort, domain.Name + " withheld declaration calls its managed port: " + name, tool, withheldMethod);
                    check(facade.GetMethod(name, all) == null, name + " has no static CLI forwarder");
                    continue;
                }
                if (domain.Name == "Library" && new[] { "AnalyzeGlobalLibraryPackage", "PlanGlobalLibraryTemplateReuse",
                    "AnalyzeHmiTemplateReference", "AnalyzeUnifiedHmiTemplateLayout" }.Contains(name))
                {
                    check(server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol.McpServer", true)!.GetMethod(name, all) == null,
                        name + " needs no static CLI forwarder");
                    continue;
                }
                var driveContract = domain.Name == "Dcc" || domain.Name == "Startdrive" || domain.Name == "Teamcenter";
                if (driveContract)
                    check(tool.ReturnType.Name == "CallToolResult", name + " exposes the V4 envelope boundary");
                if (domain.Name == "SoftwareUnitDeep" || domain.Name == "Library" || domain.Name == "Sivarc" || domain.Name == "VersionControl" || domain
                        .Name == "OnlineDownload")
                {
                    check(tool.Name.EndsWith("V4", StringComparison.Ordinal) && tool.ReturnType.Name == "CallToolResult",
                        name + " exposes the V4 envelope boundary");
                    var serviceMethodName = tool.Name.Substring(0, tool.Name.Length - "V4".Length);
                    if (domain.Name == "Library" || domain.Name == "Sivarc" || domain.Name == "VersionControl")
                        serviceMethodName = serviceMethodName switch {
                            "GetLibraryOverview" => "ReadLibraryOverview", "GetLibraryType" => "ReadLibraryType",
                            "GetSivarcRuleTree" => "ReadSivarcRuleTree", "ListSivarcBlockDefinitions" => "ReadSivarcBlockDefinitions",
                            "GenerateSivarc" => "GenerateSiVArc", "ListVersionControlWorkspaces" => "GetVersionControlWorkspaces",
                            "SynchronizeVersionControlWorkspace" => "SyncVersionControlWorkspace", _ => serviceMethodName
                        };
                    var callbacks = EngineSurface.MethodFamily(tool).Where(method =>
                        method.Name.StartsWith("<" + tool.Name + ">", StringComparison.Ordinal));
                    if (name == "CreateVersionControlWorkspace")
                    {
                        // VMFIX-16 removed the tool-class implementation; the V4 boundary previews and applies through the port.
                        var port = service.GetMethod(name, all)!;
                        bool callsPort = callbacks.Any(callback => {
                            var body = callback.GetMethodBody()!.GetILAsByteArray()!;
                            return Enumerable.Range(0, Math.Max(0, body.Length - 4)).Any(index =>
                                (body[index] == 0x28 || body[index] == 0x6f) && BitConverter.ToInt32(body, index + 1) == port.MetadataToken); });
                        EngineSurface.CheckIl(check, callsPort, name + " V4 boundary calls VersionControlPortService." + name, tool, port);
                        continue;
                    }
                    var implementation = tools.GetMethod(serviceMethodName, all)!;
                    check(implementation.GetCustomAttribute<McpServerToolAttribute>() == null,
                        name + " retains its unregistered service implementation without an alias");
                    if (name == "ImportMasterCopyFromGlobalLibrary")
                    {
                        // LOW-C: no Openness API instantiates screen items from a master copy; the V4 boundary refuses.
                        var reject = facade.GetMethods(all).Where(method => method.Name == "V4TargetReject").ToArray();
                        check(reject.Length != 0 && reject.Any(method => HmiCallsService(tool, method, tools, new HashSet<MethodBase>())),
                            name + " V4 boundary refuses through McpServer.V4TargetReject");
                        continue;
                    }
                    check(callbacks.Any(callback => {
                        var body = callback.GetMethodBody()!.GetILAsByteArray()!;
                        return Enumerable.Range(0, Math.Max(0, body.Length - 4)).Any(index =>
                            (body[index] == 0x28 || body[index] == 0x6f)
                            && BitConverter.ToInt32(body, index + 1) == implementation.MetadataToken);
                    }), name + " V4 mapping calls its original implementation");
                }
            }
        }
        foreach (var family in new[] { (Name: "EngineeringServices", Count: 10), (Name: "Reflection", Count: 7) })
        {
            var tools = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + family.Name + "Tools", true)!;
            var declarations = tools.GetMethods(all).Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray();
            check(declarations.Length == family.Count, family.Name + " ported declaration count");
            foreach (var tool in declarations)
            {
                var name = tool.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
                check(tool.ReturnType.Name == "CallToolResult", name + " preserves the V4 envelope boundary");
                foreach (var parameter in tool.GetParameters())
                    check(!parameter.Name!.EndsWith("Json", StringComparison.Ordinal), name + " retains typed input: " + parameter.Name);
            }
        }
        foreach (var domain in new[] { (Name: "HmiExchange", Count: 13), (Name: "HmiDescribe", Count: 6), (Name: "HmiTagDeletion", Count: 1) })
        {
            var service = server.GetType("TiaMcp.ToolPipeline.Siemens.Services." + domain.Name + (domain.Name == "Library" ? "PortService" : "Service"), true)!;
            var tools = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + domain.Name + "Tools", true)!;
            var methods = tools.GetMethods(all).Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null).ToArray();
            check(methods.Length == domain.Count, domain.Name + " tool count");
            if (domain.Name == "HmiExchange")
                check(methods.Select(method => method.GetCustomAttribute<McpServerToolAttribute>()!.Name).OrderBy(name => name)
                    .SequenceEqual(new[] { "ListHmiScreens", "ListHmiTagTables", "ListHmiTags", "ListHmiConnections",
                        "ExportHmiScreen", "ExportHmiTagTable", "ExportHmiConnection", "ExportHmiProgram",
                        "ImportHmiScreen", "ImportHmiTagTable", "ImportHmiConnection",
                        "ImportHmiScreensFromDirectory", "ImportHmiTagTablesFromDirectory" }.OrderBy(name => name)),
                    "HMI exchange registers exactly the V4 names without legacy aliases");
            foreach (var tool in methods)
            {
                var name = tool.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
                string serviceName = domain.Name == "HmiExchange" && name.StartsWith("ListHmi", StringComparison.Ordinal)
                    ? "Get" + name.Substring(4) : name;
                if (domain.Name == "HmiDescribe")
                {
                    check(tool.Name.EndsWith("V4", StringComparison.Ordinal), name + " exposes its V4 boundary");
                    var implementation = tools.GetMethod(tool.Name.Substring(0, tool.Name.Length - 2), all)!;
                    check(implementation.GetCustomAttribute<McpServerToolAttribute>() == null,
                        name + " retains an unregistered implementation without an alias");
                    check(HmiCallsService(tool, implementation, tools, new HashSet<MethodBase>()),
                        name + " V4 boundary calls its original implementation");
                }
                if (name != "CompileHmiDiagnostics")
                {
                    var called = service.GetMethod(serviceName, all)!;
                    bool callsService = HmiCallsService(tool, called, tools, new HashSet<MethodBase>());
                    EngineSurface.CheckIl(check, callsService,
                        name + " calls its service or shared compiler", tool, called);
                }
                check(tool.ReturnType == typeof(ModelContextProtocol.Protocol.CallToolResult), name + " returns the V4 envelope carrier");
            }
        }
    }

    internal static void RunHostDomains(Assembly worker, Action<bool, string> check, string mode = "--domain-shape")
    {
        RunHostChecks(worker, check, mode, document =>
                check(document.RootElement.GetArrayLength() == (mode == "--domain-shape" ? 50 : 16),
                    "Moved host domain receipt has the exact reviewed result count"));
    }

    internal static void RunHelper(Assembly worker, Action<bool, string> check, string mode) => RunHostChecks(worker, check, mode, null);

    internal static void RunReleaseChecks(Assembly worker, Action<bool, string> check, string mode)
        => RunHostChecks(worker, check, mode + " " + Program.ReleaseKey(worker), null);

    private static void RunHostChecks(Assembly worker, Action<bool, string> check, string mode, Action<System.Text.Json.JsonDocument>? verifyCount)
    {
        string binary = System.IO.Path.Combine(AppContext.BaseDirectory, "host-domain", "TiaMcp.ToolPipeline.Tests.dll");
        string expectedHash = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "host-domain", "helper.sha256")).Trim();
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var stream = System.IO.File.OpenRead(binary))
            if (!string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Moved host domain binary differs from this build's pinned helper.");
        var start = new System.Diagnostics
            .ProcessStartInfo("dotnet", "\"" + binary + "\" " + mode + " --bundle-directory \"" + Program.HostDirectory(worker) + "\"") {
            WorkingDirectory = System.IO.Path.GetDirectoryName(binary)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120000))
            throw new TimeoutException("Moved host domain process did not complete within 120 seconds; PID " + process.Id + ".");
        var lines = output.GetAwaiter().GetResult();
        var receipt = lines.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .SingleOrDefault(line => line.StartsWith("HOST-DOMAIN:", StringComparison.Ordinal));
        if (receipt == null)
            throw new InvalidOperationException("Moved host domain process produced no receipt; exit " + process.ExitCode + ": " + lines + errors.GetAwaiter()
                .GetResult());
        using var document = System.Text.Json.JsonDocument.Parse(receipt.Substring("HOST-DOMAIN:".Length));
        if (verifyCount == null && document.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException("Host check process returned an empty receipt for " + mode);
        verifyCount?.Invoke(document);
        foreach (var result in document.RootElement.EnumerateArray()) check(result.GetProperty("ok").GetBoolean(), result.GetProperty("name").GetString()!);
        if (verifyCount != null)
            check(process.ExitCode == 0, "Moved host domain process completed: " + errors.GetAwaiter().GetResult());
        else if (process.ExitCode != 0)
            throw new InvalidOperationException("Host check process failed: " + errors.GetAwaiter().GetResult());
    }

    private static readonly Dictionary<short, OpCode> HmiOpCodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!).ToDictionary(op => op.Value);

    // V4 adapters invoke the original service through captured delegates and, for classic HMI, a response helper.
    // Follow only methods reachable from this entry within its tool type; unrelated tool calls cannot satisfy the check.
    internal static bool HmiCallsService(MethodBase caller, MethodInfo service, Type owner, HashSet<MethodBase> seen)
    {
        if (!seen.Add(caller)) return false;
        var il = caller.GetMethodBody()?.GetILAsByteArray() ?? Array.Empty<byte>();
        for (int i = 0; i < il.Length;)
        {
            short code = il[i++] == 0xfe ? (short)(0xfe00 | il[i++]) : (short)il[i - 1];
            var op = HmiOpCodes[code];
            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn)
            {
                var target = caller.Module.ResolveMethod(BitConverter.ToInt32(il, i));
                if (target == service) return true;
                var declaring = target!.DeclaringType;
                while (declaring != null && declaring != owner) declaring = declaring.DeclaringType;
                if (declaring == owner && HmiCallsService(target, service, owner, seen)) return true;
            }
            i += op.OperandType == OperandType.InlineNone ? 0
                : op.OperandType == OperandType.ShortInlineBrTarget || op.OperandType == OperandType.ShortInlineI || op.OperandType == OperandType
                    .ShortInlineVar ? 1
                : op.OperandType == OperandType.InlineVar ? 2
                : op.OperandType == OperandType.InlineI8 || op.OperandType == OperandType.InlineR ? 8
                : op.OperandType == OperandType.InlineSwitch ? 4 + 4 * BitConverter.ToInt32(il, i) : 4;
        }
        return false;
    }
}
