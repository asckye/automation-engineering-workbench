using System.Diagnostics;
using TiaMcp.Engine.Tests.Shared;
using Xunit;

// GIT-SAFE-1 item 4: stdin is written beside the exit wait. The child is this test executable in --local-process-fixture mode.
public sealed class LocalProcessInputTests
{
    private const int ExitCode = 23;
    private static readonly string Input = new('x', 1024 * 1024);

    [Fact]
    public async Task Child_that_exits_before_reading_reports_its_exit_code_and_stderr()
    {
        string directory = TempDirectory();
        try
        {
            var result = await TiaOpenness.Shared.LocalProcess.Run(Fixture, new[] { "--local-process-fixture", "exit" }, directory, Input, 60);
            Assert.False(result.TimedOut);
            Assert.True(result.ExitCode == ExitCode, FixtureExit.Describe(result.ExitCode, result.Stderr));
            Assert.Contains("fixture exits without reading stdin", result.Stderr);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Child_that_never_reads_times_out_and_its_process_tree_is_stopped()
    {
        string directory = TempDirectory();
        try
        {
            const int timeoutSeconds = 3;
            var watch = Stopwatch.StartNew();
            var run = TiaOpenness.Shared.LocalProcess.Run(Fixture, new[] { "--local-process-fixture", "hold", directory }, directory, Input,
                timeoutSeconds);
            var settled = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds + 5)));
            watch.Stop();
            Assert.True(settled == run, "LocalProcess.Run did not return within the timeout plus five seconds.");
            var result = await run;
            Assert.True(result.TimedOut, FixtureExit.Describe(result.ExitCode, result.Stderr));
            int child = ProcessId(directory, "child.pid");
            int grandchild = ProcessId(directory, "grandchild.pid");
            Assert.Contains("grandchild " + grandchild, result.Stdout);
            Assert.True(Gone(child), "The timed-out child " + child + " is still running.");
            Assert.True(Gone(grandchild), "The grandchild " + grandchild + " of the timed-out child is still running.");
        }
        finally
        {
            StopLeftovers(directory);
            Directory.Delete(directory, true);
        }
    }

    // A grandchild that inherited stdout and stderr outlives the child; the call returns without waiting for it.
    [Fact]
    public async Task Grandchild_holding_the_output_pipes_does_not_keep_the_call_open()
    {
        string directory = TempDirectory();
        try
        {
            var run = TiaOpenness.Shared.LocalProcess.Run(Fixture, new[] { "--local-process-fixture", "spawn", directory }, directory, null, 30);
            var settled = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.True(settled == run, "LocalProcess.Run waited for the grandchild that holds the output pipes.");
            var result = await run;
            Assert.True(result.ExitCode == 0, FixtureExit.Describe(result.ExitCode, result.Stderr));
            Assert.False(result.TimedOut);
            Assert.True(result.OutputTruncated, "Output whose drain was abandoned must count as incomplete.");
            Assert.False(result.DataComplete);
            // The child exited by itself, so its descendants are not the runner's to stop.
            using var grandchild = Running(ProcessId(directory, "grandchild.pid"));
            Assert.NotNull(grandchild);
        }
        finally
        {
            StopLeftovers(directory);
            Directory.Delete(directory, true);
        }
    }

    // After the call returns, nothing of the runner may still read the pipes the grandchild holds: a read left running would
    // pin a thread per call. The grandchild writes 1 MiB once told to; a read end still open and read takes it all
    // ("read"), a closed one fails the write at once ("closed"). Neither outcome depends on timing.
    [Fact]
    public async Task Repeated_calls_leave_no_read_running_on_pipes_a_grandchild_still_holds()
    {
        var outcomes = new List<string>();
        for (int call = 0; call < 3; call++)
        {
            string directory = TempDirectory();
            try
            {
                var result = await TiaOpenness.Shared.LocalProcess.Run(Fixture, new[] { "--local-process-fixture", "spawn", directory, "write" },
                    directory, null, 30);
                Assert.True(result.ExitCode == 0, FixtureExit.Describe(result.ExitCode, result.Stderr));
                Assert.True(result.OutputTruncated);
                File.WriteAllText(Path.Combine(directory, "go"), "");
                string outcome = Path.Combine(directory, "outcome");
                var deadline = Stopwatch.StartNew();
                while (!File.Exists(outcome) && deadline.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(100);
                Assert.True(File.Exists(outcome), "The grandchild's write neither finished nor failed: a read end is open but unread.");
                outcomes.Add(File.ReadAllText(outcome));
            }
            finally
            {
                StopLeftovers(directory);
                Directory.Delete(directory, true);
            }
        }
        Assert.Equal(new[] { "closed", "closed", "closed" }, outcomes);
    }

    internal static int RunFixture(string[] args)
    {
        if (args[1] == "exit")
        {
            Console.Error.WriteLine("fixture exits without reading stdin");
            return ExitCode;
        }
        if (args[1] == "spawn")
        {
            // The grandchild inherits this process's stdout and stderr pipes and sleeps (or writes when told to); the child
            // exits at once.
            var start = new ProcessStartInfo(Fixture) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--local-process-fixture");
            if (args.Length > 3 && args[3] == "write")
            {
                // Inherited handles keep their value, so the grandchild can write to this process's stdout pipe directly.
                start.ArgumentList.Add("write-when-told"); start.ArgumentList.Add(args[2]);
                start.ArgumentList.Add(GetStdHandle(-11).ToInt64().ToString());
            }
            else start.ArgumentList.Add("sleep");
            using var grandchild = Process.Start(start)!;
            File.WriteAllText(Path.Combine(args[2], "grandchild.pid"), grandchild.Id.ToString());
            return 0;
        }
        if (args[1] == "write-when-told")
        {
            var deadline = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(args[2], "go")) && deadline.Elapsed < TimeSpan.FromSeconds(60)) Thread.Sleep(50);
            // The raw handle: Console streams drop broken-pipe errors.
            string outcome;
            try
            {
                var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(new IntPtr(long.Parse(args[3])), false);
                using var output = new FileStream(handle, FileAccess.Write, 1);
                output.Write(new byte[1024 * 1024]);
                output.Flush();
                outcome = "read";
            }
            catch (IOException) { outcome = "closed"; }
            File.WriteAllText(Path.Combine(args[2], "outcome"), outcome);
            Thread.Sleep(TimeSpan.FromSeconds(60));
            return 0;
        }
        if (args[1] == "hold")
        {
            File.WriteAllText(Path.Combine(args[2], "child.pid"), Environment.ProcessId.ToString());
            var start = new ProcessStartInfo(Fixture) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--local-process-fixture"); start.ArgumentList.Add("sleep");
            using var grandchild = Process.Start(start)!;
            File.WriteAllText(Path.Combine(args[2], "grandchild.pid"), grandchild.Id.ToString());
            Console.WriteLine("grandchild " + grandchild.Id);
            Console.Out.Flush();
        }
        // Neither the child nor the grandchild reads stdin; the runner must stop both at its timeout.
        Thread.Sleep(TimeSpan.FromSeconds(60));
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern IntPtr GetStdHandle(int handle);

    private static string Fixture => Path.ChangeExtension(typeof(LocalProcessInputTests).Assembly.Location, ".exe");

    private static string TempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "local-process-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static int ProcessId(string directory, string name)
    {
        string file = Path.Combine(directory, name);
        Assert.True(File.Exists(file), "The fixture did not record " + name + " before the timeout; it may not have started.");
        Assert.True(int.TryParse(File.ReadAllText(file), out int pid), name + " does not hold a process id.");
        return pid;
    }

    private static bool Gone(int pid)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (Running(pid) == null) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    // Only a process that is still this test executable is ours to stop after a failed run.
    private static Process? Running(int pid)
    {
        try
        {
            var process = Process.GetProcessById(pid);
            if (!process.HasExited && string.Equals(process.MainModule?.FileName, Fixture, StringComparison.OrdinalIgnoreCase)) return process;
            process.Dispose();
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        return null;
    }

    private static void StopLeftovers(string directory)
    {
        foreach (string name in new[] { "grandchild.pid", "child.pid" })
        {
            string file = Path.Combine(directory, name);
            if (!File.Exists(file) || !int.TryParse(File.ReadAllText(file), out int pid)) continue;
            using var process = Running(pid);
            if (process == null) continue;
            process.Kill();
            process.WaitForExit(5000);
        }
    }
}
