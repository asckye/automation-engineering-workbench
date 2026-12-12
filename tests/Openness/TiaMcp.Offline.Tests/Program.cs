using System;

namespace TiaMcp.Offline.Tests
{
    internal static class Program
    {
        private static int Main(string[] args) => TiaMcp.Tests.Shared.FixtureCrashGuard.Run(() => Run(args));

        private static int Run(string[] args)
        {
            if (args.Length == 2 && args[0] == "--local-process-fixture") return McpLocalProcessTests.Child(args[1]);
            Console.Error.WriteLine("Use dotnet run --project eng/release -- test-suites -Suite offline, or dotnet test on this project.");
            return 2;
        }
    }
}
