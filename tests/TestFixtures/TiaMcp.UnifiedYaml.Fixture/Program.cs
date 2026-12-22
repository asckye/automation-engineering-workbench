using System;
using System.IO;
using TiaMcp.PlcWorker.Siemens.Services;

// Reads Status.hmi.yml from a directory through one of the two worker codecs: document <directory> or pair <directory>.
internal static class Program
{
    private static int Main(string[] args) => TiaMcp.Tests.Shared.FixtureCrashGuard.Run(() =>
    {
        if (args[0] == "document")
        {
            foreach (var row in UnifiedDocumentCodec.Document(File.ReadAllText(Path.Combine(args[1], "Status.hmi.yml")), "f", ".yml"))
                Console.WriteLine(row["path"] + " " + row["status"] + (row.TryGetValue("code", out var code) ? " " + code : ""));
            return 0;
        }
        try { UnifiedScriptFileCodec.ReadPair(args[1], "Status"); Console.WriteLine("read"); }
        catch (Exception error) { Console.WriteLine("refused " + error.GetType().Name + ": " + error.Message); }
        return 0;
    });
}
