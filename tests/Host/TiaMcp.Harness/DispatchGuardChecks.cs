using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

internal static partial class Program
{
    private static string WorkerQuote(string value)
    {
        var result=new System.Text.StringBuilder("\""); int slashes=0;
        foreach(char ch in value) { if(ch=='\\'){slashes++;continue;} result.Append('\\',ch=='"'?slashes*2+1:slashes).Append(ch); slashes=0; }
        return result.Append('\\',slashes*2).Append('"').ToString();
    }
    private static async Task ChildStdinTests()
    {
        int before = Passed, failures = 0;
        var previous = Console.InputEncoding;
        async Task Run(string label, Func<Task> test)
        {
            try { await Test(label, async () => {
                var encoding = Console.InputEncoding;
                await test();
                Check(Console.InputEncoding.CodePage == encoding.CodePage &&
                    Console.InputEncoding.GetPreamble().SequenceEqual(encoding.GetPreamble()), "Console input encoding was not restored");
                if (encoding.GetPreamble().Length == 0)
                    Check(ReferenceEquals(Console.InputEncoding, encoding), "BOM-free console encoding was unnecessarily replaced");
            }); }
            catch (Exception ex) { failures++; Console.Error.WriteLine("FAIL " + label + ": " + ex); }
        }
        try {
            // Deliberately undo the host workaround: both producers must own their encoding.
            foreach (var encoding in new[] { System.Text.Encoding.UTF8, System.Text.Encoding.GetEncoding(936), new System.Text.UTF8Encoding(false) }) {
                Console.InputEncoding = encoding;
                foreach (string? input in new[] { "{\"value\":\"中文🟦\"}\nsecond\n", "", null }) {
                    await Run("LocalProcess stdin/EOF under CP" + encoding.CodePage + " (" + (input == null ? "null" : input.Length.ToString()) + ")", async () => {
                        string hex = await LocalProcessInput(input);
                        Check(hex == BitConverter.ToString(new System.Text.UTF8Encoding(false).GetBytes(input ?? "")), "Child bytes differ: " + hex);
                    });
                }
                await Run("failed child start restores CP" + encoding.CodePage + " and preserves the start error", async () => {
                    string missing = Path.Combine(Environment.CurrentDirectory, "missing-child-" + Guid.NewGuid().ToString("N") + ".exe");
                    await Fault(LocalProcessInput("", missing), typeof(System.ComponentModel.Win32Exception));
                });
                await Run("concurrent LocalProcess starts preserve CP" + encoding.CodePage, async () => {
                    await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () => {
                        string hex = await LocalProcessInput("中文🟦\n");
                        Check(hex == "E4-B8-AD-E6-96-87-F0-9F-9F-A6-0A", "Concurrent child bytes differ: " + hex);
                    })));
                });
            }
        }
        finally { Console.InputEncoding = previous; }
        Console.WriteLine("COMPLETE: " + (Passed - before) + " child stdin checks passed; " + failures + " failed");
        Check(failures == 0, "Child stdin regression failed");
    }

    private static async Task<string> LocalProcessInput(string? input, string? executable = null)
    {
        var type = FindServerType(Server, "TiaMcp.Shared.LocalProcess");
        var task = (Task)type.GetMethod("Run")!.Invoke(null, new object?[] {
            executable ?? Assembly.GetExecutingAssembly().Location, new[] { "stdin-hex-fixture" },
            Environment.CurrentDirectory, input, 5, 1024 * 1024, null })!;
        await Bounded(AsResult(task), 10000);
        object result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        Check((bool)result.GetType().GetProperty("Success")!.GetValue(result)!, "Hex child failed or did not receive EOF");
        return ((string)result.GetType().GetProperty("Stdout")!.GetValue(result)!).Trim();
    }
}
