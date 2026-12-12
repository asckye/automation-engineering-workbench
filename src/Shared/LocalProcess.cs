#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TiaOpenness.Shared
{
    /// <summary>Process I/O shared by the desktop and MCP adapters; no transport or Siemens dependency.</summary>
    public static class LocalProcess
    {
        public static async Task<LocalProcessResult> Run(string executable, IEnumerable<string> arguments,
            string directory, string input, int timeoutSeconds, int maxOutputCharacters = 1024 * 1024,
            IReadOnlyDictionary<string, string> environment = null)
        {
            if (!Path.IsPathRooted(directory) || !Directory.Exists(directory))
                throw new ArgumentException("workingDirectory must be an existing absolute directory.");
            if (timeoutSeconds < 1 || timeoutSeconds > 300) throw new ArgumentException("timeoutSeconds must be 1..300.");
            if (maxOutputCharacters < 1) throw new ArgumentOutOfRangeException(nameof(maxOutputCharacters));
            var start = new ProcessStartInfo(executable, string.Join(" ", arguments.Select(ProcessArguments.Quote)))
            {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            if (environment != null)
                foreach (var item in environment) start.EnvironmentVariables[item.Key] = item.Value;
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            using (var process = new Process { StartInfo = start })
            {
                if (!ChildProcessInput.Start(process)) throw new InvalidOperationException("Process did not start.");
                using (var abandon = new CancellationTokenSource())
                {
                    var stdoutTask = Drain(process.StandardOutput, stdout, maxOutputCharacters, abandon.Token);
                    var stderrTask = Drain(process.StandardError, stderr, maxOutputCharacters, abandon.Token);
                    // stdin is written beside the exit wait, so the timeout counts from process start and a child that
                    // never reads cannot block the caller; one that exits early reports its own exit code and stderr.
                    var stdinTask = Task.Run(() => WriteInput(process, input));
                    bool finished = await Task.Run(() => process.WaitForExit(timeoutSeconds * 1000)).ConfigureAwait(false);
                    if (!finished)
                    {
                        // The command owns this process tree; preserve the MCP runner's timeout cleanup. A child that exited by
                        // itself never reaches this branch, so descendants it left running are not stopped.
                        try
                        {
#if NETFRAMEWORK
                            using (var killer = Process.Start(new ProcessStartInfo(
                                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
                                "/PID " + process.Id + " /T /F")
                                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                                if (killer != null) await Task.Run(() => killer.WaitForExit(5000)).ConfigureAwait(false);
                            if (!process.HasExited) process.Kill();
#else
                            process.Kill(entireProcessTree: true);
#endif
                        }
                        catch (Exception error) when (error is InvalidOperationException or AggregateException
                            or System.ComponentModel.Win32Exception)
                        { /* swallow(teardown): the bounded exit wait below decides; a child that survives is reported as timed out */ }
                    }
                    bool exited = await Task.Run(() => process.WaitForExit(ExitGraceMilliseconds)).ConfigureAwait(false);
                    // A descendant that inherited stdout or stderr keeps the pipes open after the child is gone. Past a short
                    // grace the reads are cancelled and the output counts as incomplete, so callers that need all of it fail closed.
                    var drained = Task.WhenAll(stdoutTask, stderrTask, stdinTask);
                    Observe(drained);
                    if (exited && await Task.WhenAny(drained, Task.Delay(DrainGraceMilliseconds)).ConfigureAwait(false) == drained)
                    {
                        bool[] truncated = await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                        return new LocalProcessResult(process.ExitCode, !finished, Snapshot(stdout), Snapshot(stderr), truncated.Any(t => t));
                    }
                    Observe(stdoutTask); Observe(stderrTask); Observe(stdinTask);
                    bool outputComplete = stdoutTask.Status == TaskStatus.RanToCompletion && !stdoutTask.Result
                        && stderrTask.Status == TaskStatus.RanToCompletion && !stderrTask.Result;
                    var result = new LocalProcessResult(exited ? process.ExitCode : -1, !finished || !exited, Snapshot(stdout),
                        Snapshot(stderr), !outputComplete);
                    abandon.Cancel();
#if !NETFRAMEWORK
                    // The pipes are synchronous handles, so a pending read blocks a thread that the token does not reach;
                    // cancelling the handle's I/O ends it.
                    if (OperatingSystem.IsWindows())
                        foreach (var reader in new[] { process.StandardOutput, process.StandardError })
                            if (reader.BaseStream is FileStream pipe) CancelIoEx(pipe.SafeFileHandle, IntPtr.Zero);
#endif
                    // Once the cancelled reads have ended, closing the read ends lets nothing hold a thread for the descendant.
                    var reads = Task.WhenAll(stdoutTask, stderrTask);
                    if (await Task.WhenAny(reads, Task.Delay(CancelGraceMilliseconds)).ConfigureAwait(false) == reads)
                    {
                        process.StandardOutput.Dispose();
                        process.StandardError.Dispose();
                    }
                    return result;
                }
            }
        }

        private const int DrainGraceMilliseconds = 5000;
        private const int ExitGraceMilliseconds = 5000;
        private const int CancelGraceMilliseconds = 1000;

#if !NETFRAMEWORK
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        private static extern bool CancelIoEx(System.Runtime.InteropServices.SafeHandle file, IntPtr overlapped);
#endif

        // A read or write that is given up on may still end with a fault later; observe and drop it.
        private static void Observe(Task task)
            => task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        private static string Snapshot(StringBuilder text)
        {
            lock (text) return text.ToString();
        }

        private static void WriteInput(Process process, string input)
        {
            try
            {
#if NETFRAMEWORK
                // Framework Process.Dispose/Close only nulls the stream fields, so leaving
                // its original writer untouched cannot flush it during process cleanup.
                using (var stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)))
#else
                using (var stdin = process.StandardInput)
#endif
                {
                    stdin.AutoFlush = false;
                    if (input != null) stdin.Write(input);
                }
            }
            catch (IOException) /* swallow(teardown): a broken pipe means the child stopped reading; its exit code and stderr say why */ { }
        }

        // A cancelled read ends with OperationCanceledException; Run has then already reported the output as incomplete.
        private static async Task<bool> Drain(StreamReader reader, StringBuilder result, int limit, CancellationToken abandon)
        {
            var buffer = new char[8192];
            int read;
            bool truncated = false;
#if NETFRAMEWORK
            // Framework pipe reads take no token; a read given up on ends when the last holder of the pipe exits.
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
#else
            while ((read = await reader.ReadAsync(buffer.AsMemory(), abandon).ConfigureAwait(false)) > 0)
#endif
            {
                // Locked: a drain that was given up on may still append while Run takes its snapshot.
                lock (result)
                {
                    int take = Math.Min(read, limit - result.Length);
                    if (take < read) truncated = true;
                    result.Append(buffer, 0, take);
                }
            }
            return truncated;
        }
    }

    internal static class ChildProcessInput
    {
#if NETFRAMEWORK
        private static readonly object StartSync = new object();
#endif

        internal static bool Start(Process process)
        {
#if NETFRAMEWORK
            lock (StartSync)
            {
                var previous = Console.InputEncoding;
                if (previous.GetPreamble().Length == 0) return process.Start();
                bool changed = false;
                try
                {
                    // P2-06: Framework AutoFlush emits the preamble inside Process.Start,
                    // before a caller can replace StandardInput with a UTF-8 writer.
                    // Setting Console.InputEncoding also discards Console.In and its buffered input, so a
                    // host that reads Console.In concurrently must install a BOM-free InputEncoding at
                    // startup (the engine's Program.cs does), which makes this switch a no-op there.
                    try { Console.InputEncoding = new UTF8Encoding(false); changed = true; }
                    catch (Exception) /* swallow(env-probe): a host without a console must still attempt child process startup */ { /* A host without a console must still attempt process startup. */ }
                    return process.Start();
                }
                finally
                {
                    if (changed)
                    {
                        try { Console.InputEncoding = previous; }
                        catch (Exception) /* swallow(teardown): the console may disappear before its encoding is restored; preserve the startup outcome */ { /* The console may have disappeared; preserve the process startup outcome. */ }
                    }
                }
            }
#else
            process.StartInfo.StandardInputEncoding = new UTF8Encoding(false);
            return process.Start();
#endif
        }
    }

    public sealed class LocalProcessResult
    {
        public int ExitCode { get; }
        public bool TimedOut { get; }
        public string Stdout { get; }
        public string Stderr { get; }
        public bool OutputTruncated { get; }
        public bool Success => !TimedOut && ExitCode == 0;
        public bool DataComplete => !TimedOut && !OutputTruncated;

        internal LocalProcessResult(int exitCode, bool timedOut, string stdout, string stderr, bool truncated)
        {
            ExitCode = exitCode; TimedOut = timedOut; Stdout = stdout; Stderr = stderr; OutputTruncated = truncated;
        }
    }
}
