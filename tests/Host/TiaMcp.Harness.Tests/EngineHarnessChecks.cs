using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using TiaMcp.Tests.Shared;
using Xunit;
using Xunit.Sdk;

[XunitTestCaseDiscoverer("TiaMcp.Tests.Shared.CheckTheoryDiscoverer", "TiaMcp.Harness.Tests")]
public sealed class CheckTheoryAttribute : TheoryAttribute { }

// The net48 engine harness modes and the native safety self-test, one counted row per PASS line they print.
// Each run also adds one row proving that it exited 0 and that its COMPLETE count equals its PASS rows,
// so a run that stops early or prints fewer checks fails. A missing worker, SDK or program fails; nothing skips.
public sealed class EngineHarnessChecks
{
    private static readonly string[] Releases = ["20", "21"];
    private static readonly Regex Complete = new(@"(?m)^COMPLETE: (\d+) ");

    [CheckTheory]
    [MemberData(nameof(EngineeringApiRows), DisableDiscoveryEnumeration = true)]
    public void EngineeringApi(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(HardwareContractRows), DisableDiscoveryEnumeration = true)]
    public void HardwareContracts(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(UsageContractRows), DisableDiscoveryEnumeration = true)]
    public void UsageContracts(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(ChildStdinRows), DisableDiscoveryEnumeration = true)]
    public void ChildStdin(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(HmiScreenTraversalRows), DisableDiscoveryEnumeration = true)]
    public void HmiScreenTraversal(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(NativeSafetyRows), DisableDiscoveryEnumeration = true)]
    public void NativeSafety(CheckRow row) => row.Verify();

    [CheckTheory]
    [MemberData(nameof(WorkerClosureRows), DisableDiscoveryEnumeration = true)]
    public void WorkerClosure(CheckRow row) => row.Verify();

    // The harness carries its own ModelContextProtocol, TiaMcp.Logic and TiaMcp.Core.Protocol copies and reads TiaMcp.Runtime from the host.
    // Those copies must never hide a dependency the shipped worker folder would miss at run time.
    public static IEnumerable<object[]> WorkerClosureRows() => Releases.SelectMany(key => CheckSuite.Run("worker closure V" + key, check =>
    {
        string folder = Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory),
            TestPaths.ReleaseOutput("TiaMcp.PlcWorker", key, "Release"));
        Present(check, Directory.Exists(folder), "the eight-release table worker folder exists", folder);
        if (!Directory.Exists(folder)) return;
        var missing = UnshippedHarnessReferences(folder);
        check(missing.Length == 0,
            "the worker folder ships every ModelContextProtocol, TiaMcp.Logic, TiaMcp.Core.Protocol or TiaMcp.Runtime assembly it references"
            + (missing.Length == 0 ? "" : ": " + string.Join(", ", missing)));
    }));

    // Every dll/exe with metadata: a reference to one of the harness-supplied assemblies needs that assembly in the same folder.
    internal static string[] UnshippedHarnessReferences(string folder) => Directory.EnumerateFiles(folder)
        .Where(file => Path.GetExtension(file) is ".dll" or ".exe")
        .SelectMany(file =>
        {
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return Array.Empty<string>();
            var metadata = pe.GetMetadataReader();
            return metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
                .Where(name => name.StartsWith("ModelContextProtocol", StringComparison.Ordinal)
                    || name is "TiaMcp.Logic" or "TiaMcp.Core.Protocol" or "TiaMcp.Runtime")
                .Where(name => !File.Exists(Path.Combine(folder, name + ".dll")))
                .Select(name => Path.GetFileName(file) + " -> " + name).ToArray();
        }).OrderBy(entry => entry, StringComparer.Ordinal).ToArray();

    public static IEnumerable<object[]> EngineeringApiRows() => HarnessRows("engineering-api-only");

    public static IEnumerable<object[]> HardwareContractRows() => HarnessRows("hardware-contracts-only");

    public static IEnumerable<object[]> UsageContractRows() => HarnessRows("usage-contracts-only");

    public static IEnumerable<object[]> ChildStdinRows() => HarnessRows("child-stdin-only");

    public static IEnumerable<object[]> HmiScreenTraversalRows() => HarnessRows("hmi-traversal-only");

    public static IEnumerable<object[]> NativeSafetyRows() => Releases.SelectMany(key => CheckSuite.Run("native safety V" + key, check =>
    {
        string program = Path.Combine(AppContext.BaseDirectory, "native-v" + key, "TiaMcp.Adapters.Native.Tests.V" + key + ".exe");
        var run = Execute(check, program, ["--self-test"]);
        if (run == null) return;
        int rows = Report(check, run, "native safety V" + key);
        check(run.Output.Contains(" native harness safety checks passed; live TIA tests NOT RUN", StringComparison.Ordinal),
            "the native self-test reports that live TIA tests did not run");
        check(rows == 25, "the native self-test prints exactly 25 labeled safety checks (" + rows + ")");
    }));

    private static IEnumerable<object[]> HarnessRows(string mode) => Releases.SelectMany(key => CheckSuite.Run("engine harness " + mode + " V" + key,
        check =>
        {
            string root = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
            string worker = Path.Combine(root, TestPaths.ReleaseOutput("TiaMcp.PlcWorker", key, "Release"), "TiaMcp.PlcWorker." + key + ".exe");
            string api = Path.Combine(Environment.GetEnvironmentVariable("TIA_MCP_TEST_PUBLIC_API_ROOT") is { Length: > 0 } configured
                ? configured : Path.Combine(root, "sdk"), "TIA_V" + key + "_PublicAPI");
            string host = typeof(EngineHarnessChecks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "FoundationHostDirectory").Value!;
            // Row names stay machine-independent; a failing row names the missing path.
            Present(check, File.Exists(worker), "the eight-release table worker exists", worker);
            Present(check, Directory.Exists(api), "the V" + key + " PublicAPI directory exists", api);
            Present(check, File.Exists(Path.Combine(host, "TiaMcp.FoundationHost.dll")), "the Foundation host build exists", host);
            if (!File.Exists(worker) || !Directory.Exists(api) || !Directory.Exists(host)) return;
            string harness = Path.Combine(AppContext.BaseDirectory, "harness-net48", "TiaMcp.Harness.exe");
            var run = Execute(check, harness, [worker, mode, api, "--host-directory", host]);
            if (run != null) Report(check, run, "engine harness " + mode + " V" + key);
        }));

    private sealed record Run(int ExitCode, string Output, string Errors);

    private static void Present(Action<bool, string> check, bool present, string label, string path) =>
        check(present, present ? label : label + ": missing " + path);

    // One row per PASS line and per FAIL line (stdout or stderr), then the completion row. Returns the PASS row count.
    private static int Report(Action<bool, string> check, Run run, string name)
    {
        int passed = 0;
        foreach (string line in run.Output.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            if (line.StartsWith("PASS ", StringComparison.Ordinal)) { passed++; check(true, line.Substring(5)); }
            else if (line.StartsWith("FAIL ", StringComparison.Ordinal)) check(false, line);
        }
        foreach (string line in run.Errors.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("FAIL ", StringComparison.Ordinal)))
            check(false, line);
        var complete = Complete.Matches(run.Output);
        bool counted = complete.Count == 1 && int.Parse(complete[0].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) == passed;
        check(run.ExitCode == 0 && counted, name + " exited 0 and its COMPLETE count equals its " + passed + " PASS rows"
            + (run.ExitCode == 0 && counted ? "" : " (exit " + run.ExitCode + ", " + string.Join(" | ", complete.Select(match => match.Value.Trim()))
                + "): " + run.Errors.Trim()));
        return passed;
    }

    private static Run? Execute(Action<bool, string> check, string file, string[] arguments)
    {
        Present(check, File.Exists(file), "the program exists: " + Path.GetFileName(file), file);
        if (!File.Exists(file)) return null;
        var start = new ProcessStartInfo(file) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(file)!
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        Process? process = null;
        Exception? failure = null;
        try
        {
            process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExitAsync().WaitAsync(TestDeadlines.Hang).GetAwaiter().GetResult();
            return new Run(process.ExitCode, output.GetAwaiter().GetResult(), errors.GetAwaiter().GetResult());
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            RunCleanup(failure, () =>
            {
                using (process)
                    if (process is { HasExited: false }) StopProgram(process, file);
            });
        }
    }

    private static void RunCleanup(Exception? failure, Action cleanup)
    {
        try { cleanup(); }
        catch (Exception error) when (failure != null) { throw new AggregateException(failure, error); }
    }

    // Stop only the program this test started, after checking its image path.
    private static void StopProgram(Process process, string file)
    {
        Exception? identityFailure = null;
        try
        {
            if (!string.Equals(file, process.MainModule!.FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Program image mismatch for PID " + process.Id + ": " + process.MainModule.FileName);
        }
        catch (Exception error) when ((error is InvalidOperationException or Win32Exception) && process.HasExited)
        { /* swallow(cleanup): the owned program exited while checking its image. */ }
        catch (Exception error) { identityFailure = error; throw; }
        finally
        {
            RunCleanup(identityFailure, () => Terminate(process));
        }
    }

    private static void Terminate(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception error) when ((error is InvalidOperationException or Win32Exception) && process.HasExited)
        { /* swallow(cleanup): the owned program exited before termination. */ }
        if (!process.WaitForExit(10_000))
            throw new TimeoutException("Engine harness program PID " + process.Id + " did not exit within 10 seconds.");
    }
}
