using System;

internal static class Program
{
    private static int Main()
    {
        Console.Error.WriteLine("Use dotnet run --project eng/release -- test-suites -Suite adapter-diagnostics, or dotnet test on this project.");
        return 2;
    }
}
