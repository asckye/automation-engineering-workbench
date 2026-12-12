using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static partial class Program
{
    private static Assembly Server = null!;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    private static int Passed;
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    internal static bool HasChinese(string? value) => !string.IsNullOrEmpty(value)
        && value.Any(character => character >= '\u4e00' && character <= '\u9fff');
    private static Dictionary<string, object> Parse(string value) => Json.Deserialize<Dictionary<string, object>>(value);
    private static string Request(object id) => Json.Serialize(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name = "GetSessionState" } });
    private static string Reply(object id, object value) => Json.Serialize(new { jsonrpc = "2.0", id, result = value });
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static async Task<T> Bounded<T>(Task<T> task, int ms = 5000)
    { if (await Task.WhenAny(task, Task.Delay(ms)) != task) throw new Exception("Test operation hung"); return await task; }
    private static async Task Fault(Task task, Type type)
    {
        try { await Bounded(AsResult(task)); }
        catch (Exception ex) { if (type.IsInstanceOfType(ex)) return; throw; }
        throw new Exception("Expected " + type.Name);
    }
    private static async Task<bool> AsResult(Task task) { await task; return true; }

    private static async Task Test(string label, Func<Task> test)
    { await test(); Passed++; Console.WriteLine("PASS " + label); }

    private static Task<int> Main(string[] args) => TiaMcp.Tests.Shared.FixtureCrashGuard.RunAsync(() => Run(args));

    private static async Task<int> Run(string[] args)
    {
        // Mirror the engine's startup (Program.cs): .NET Framework writes child stdin with Console.InputEncoding,
        // which emits a UTF-8 BOM when the console code page is 65001 and the engine has not replaced it.
        try { Console.InputEncoding = new System.Text.UTF8Encoding(false); } catch (IOException) { }
        try {

            if(args.Length > 0 && args[0] == "stdin-hex-fixture") {
                using var input = Console.OpenStandardInput();
                using var bytes = new MemoryStream();
                input.CopyTo(bytes);
                Console.WriteLine(BitConverter.ToString(bytes.ToArray()));
                return 0;
            }
            int hostOption = Array.IndexOf(args, "--host-directory");
            if (hostOption >= 0)
            {
                if (hostOption + 1 >= args.Length || !Directory.Exists(args[hostOption + 1]))
                    throw new ArgumentException("--host-directory requires an existing Foundation host directory.");
                HostDirectoryOverride = Path.GetFullPath(args[hostOption + 1]);
                args = args.Take(hostOption).Concat(args.Skip(hostOption + 2)).ToArray();
            }
            string exe=Path.GetFullPath(args[0]); string dir=Path.GetDirectoryName(exe)!;
            bool hostBuildNoTia = args.Length > 1 && args[1] == "host-build-no-tia";
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>{
                string name=new AssemblyName(e.Name).Name!;
                if(hostBuildNoTia && name.StartsWith("Siemens.Engineering",StringComparison.Ordinal)) return null;
                string dependency=Path.Combine(dir,name+".dll");
                return File.Exists(dependency)?Assembly.LoadFrom(dependency):null;
            };
            // After the worker directory: Logic's own dependencies that the worker does not ship.
            AppDomain.CurrentDomain.AssemblyResolve += (_, requested) => {
                string dependency = Path.Combine(LogicDirectory, new AssemblyName(requested.Name).Name + ".dll");
                return File.Exists(dependency) ? Assembly.LoadFrom(dependency) : null;
            };
            Server=Assembly.LoadFrom(exe);
            if (args.Length > 2 && Directory.Exists(args[2]))
            {
                string release = ReleaseKey(Server);
                string directory = Path.GetFullPath(args[2]);
                if (Path.GetFileName(directory) == "TIA_V" + release + "_PublicAPI")
                    directory = release == "21" ? Path.Combine(directory, "V21", "net48") : Path.Combine(directory, "V" + release);
                AppDomain.CurrentDomain.AssemblyResolve += (_, requested) => {
                    string dependency = Path.Combine(directory, new AssemblyName(requested.Name).Name + ".dll");
                    return File.Exists(dependency) ? Assembly.LoadFrom(dependency) : null;
                };
            }

            if (args.Length >= 2 && new[] { "host-build-no-tia", "packaged-start-no-tia", "http-start-no-tia" }.Contains(args[1]))
                return FoundationHostChecks.Run(Server, args.ElementAtOrDefault(2), args[1] == "packaged-start-no-tia");
            if (args.Length >= 2 && new[] { "concurrency-only", "staging-sessions-only" }.Contains(args[1]))
                return FoundationHostChecks.Suites("tool-pipeline");

            if(args.Length > 1 && args[1] == "test-match-plc-name")
                return DeveloperChecks.MatchPlcName(Server);

            if(args.Length >= 5 && args[1] == "script-inputs-only") {
                return ScriptInputChecks.Run(Server, args[3], args[4], args.Length > 5 ? args[5] : "");
            }
            if(args.Length > 1 && args[1] == "child-stdin-only") { await ChildStdinTests(); return 0; }
            if(args.Length >= 3 && args[1] == "hmi-traversal-only") {
                // The adapter's reflection traversal of Classic and Unified screens, run in the worker's own TiaMcp.Adapter.<k> build.
                // Its labels are Chinese; the suite reads this output as UTF-8.
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                TiaMcp.Harness.HmiScreenTraversal.EngineType = FindServerType(Server, "TiaMcp.Adapters.Native.Hmi.HmiScreenTraversal");
                Check(TiaMcp.Harness.HmiScreenTraversal.EngineType.Assembly.GetName().Name == "TiaMcp.Adapter." + ReleaseKey(Server),
                    "HMI screen traversal is not the worker's adapter build");
                TiaMcp.Harness.HmiScreenTraversalTests.Run((ok, message) => { Check(ok, message); Passed++; Console.WriteLine("PASS " + message); });
                Check(Passed == 18, "Incomplete adapter HMI screen traversal: " + Passed + " of 18 checks");
                Console.WriteLine("COMPLETE: " + Passed + " adapter HMI screen traversal checks passed");
                return 0;
            }

            if(args.Length > 1 && args[1] == "worker-supervisor-only") return FoundationHostChecks.Suites("worker-robustness");
            if(args.Length >= 3 && (args[1] == "engineering-api-only" || args[1] == "hardware-contracts-only")) {
                if(args[1] == "hardware-contracts-only") {
                    DomainShapeChecks
                        .RunReleaseChecks(Server, (ok, message) => { Check(ok, message); Passed++; Console.WriteLine("PASS " + message); },
                            "--hardware-contracts");
                    Console.WriteLine("COMPLETE: " + Passed + " hardware contract checks passed");
                    return 0;
                }
                if(args[1] == "engineering-api-only") {
                    Action<bool,string> shapeCheck = (ok, message) => { Check(ok, message); Passed++; Console.WriteLine("PASS " + message); };
                    EngineSurfaceChecks.Run(Server, shapeCheck);
                    ProjectSecurityShapeChecks.Run(Server, shapeCheck);
                    SafetyShapeChecks.Run(Server, shapeCheck);
                    SecurityDeepShapeChecks.Run(Server, shapeCheck);
                    SafetyValidationShapeChecks.Run(Server, shapeCheck);
                    EngineeringApiShapeTests.Run(Server, shapeCheck);
                    BindingAndTagShapeChecks.Run(Server, shapeCheck);
                    DeviceTransferShapeChecks.Run(Server, shapeCheck);
                    PlcBlockServicesShapeChecks.Run(Server, shapeCheck);
                    HardwareServicesShapeChecks.Run(Server, shapeCheck);
                    UnifiedUiModelShapeChecks.Run(Server, shapeCheck);
                    MotionProDiagClassicHmiShapeChecks.Run(Server, shapeCheck);
                    RuntimeChannelsShapeChecks.Run(Server, shapeCheck);
                    SimulationDocumentationShapeChecks.Run(Server, shapeCheck);
                    UnifiedScreenItemShapeChecks.Run(Server, shapeCheck);
                    UnifiedExchangeShapeChecks.Run(Server, shapeCheck);
                    HardwareNetworkShapeChecks.Run(Server, shapeCheck);
                    LibraryDeepShapeChecks.Run(Server, shapeCheck);
                    SessionAndHardwareShapeChecks.Run(Server, shapeCheck);
                    SoftwareUnitDeepShapeChecks.Run(Server, shapeCheck);
                    PlcDomainShapeChecks.Run(Server, shapeCheck);
                    TechnologyMappingShapeChecks.Run(Server, shapeCheck);
                    ClassicHmiFoldersShapeChecks.Run(Server, shapeCheck);
                    SivarcShapeChecks.Run(Server, shapeCheck);
                    StartdriveShapeChecks.Run(Server, shapeCheck);
                    DccShapeChecks.Run(Server, shapeCheck);
                    TestSuiteShapeChecks.Run(Server, shapeCheck);
                    TeamcenterShapeChecks.Run(Server, shapeCheck);
                    CfcShapeChecks.Run(Server, shapeCheck);
                    EngineeringAuditRuntimeChecks.Run(Server, shapeCheck);
                    DomainShapeChecks.RunReleaseChecks(Server, shapeCheck, "--engineering-shape");
                    Console.WriteLine("COMPLETE: " + Passed + " engineering API checks passed");
                    return 0;
                }
            }
            if(args.Length >= 3 && args[1] == "usage-contracts-only") {
                PilotToolChecks.UsageServesEveryMigratedExampleAgainstItsActualSchema(Server,
                    (ok, message) => { Check(ok, message); Passed++; Console.WriteLine("PASS " + message); });
                Console.WriteLine("COMPLETE: " + Passed + " V4 usage contract checks passed");
                return 0;
            }

            if (args.Length > 1) throw new ArgumentException("Unknown harness mode or missing arguments: " + args[1]);
            await ChildStdinTests();
            return FoundationHostChecks.Run(Server, args.ElementAtOrDefault(2));
        } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
