using System;
using System.IO;
using System.Reflection;

internal static class DeveloperChecks
{
    private static int checks;
    private static int failures;

    private static void Check(bool condition, string description)
    {
        checks++;
        if (condition) Console.WriteLine("PASS " + description);
        else { failures++; Console.Error.WriteLine("FAIL " + description); }
    }

    internal static int MatchPlcName(Assembly server)
    {
        Reset();
        var type = Program.FindServerType(server, "TiaMcpServer.Siemens.Guard");
        var method = type.GetMethod("MatchPlcName", BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException(type.FullName, "MatchPlcName");
        void Match(string label, string[] available, string token, string? expected)
        {
            var got = method.Invoke(null, new object[] { available, token }) as string;
            Check(string.Equals(got, expected, StringComparison.Ordinal),
                $"{label,-22} '{token}' -> {(got == null ? "<null>" : got)}");
        }

        Match("single exact", new[] { "PLC_1" }, "PLC_1", "PLC_1");
        Match("single case", new[] { "PLC_1" }, "plc_1", "PLC_1");
        Match("single trim", new[] { "PLC_1" }, " PLC_1 ", "PLC_1");
        Match("single wrong name", new[] { "PLC_1" }, "garbage", null);
        Match("single substr", new[] { "PLC_1" }, "plc", null);
        Match("single omitted", new[] { "PLC_1" }, "", "PLC_1");

        var multi = new[] { "MainPLC", "SafetyPLC", "PLC_1" };
        Match("multi exact", multi, "SafetyPLC", "SafetyPLC");
        Match("multi case", multi, "safetyplc", "SafetyPLC");
        Match("multi trim", multi, " SafetyPLC ", "SafetyPLC");
        Match("multi substr", multi, "Safety", null);
        Match("multi ambiguous", multi, "PLC", null);
        Match("multi not-found", multi, "NoSuch", null);
        Match("multi empty", multi, "", null);

        var two = new[] { "PLC_1", "PLC_2" };
        Match("two exact", two, "PLC_2", "PLC_2");
        Match("two digit", two, "1", null);
        Match("two ambiguous", two, "PLC", null);
        Match("empty list", Array.Empty<string>(), "PLC_1", null);
        Console.WriteLine($"RESULT: {checks} passed, {failures} failed");
        return failures == 0 ? 0 : 1;
    }

    private static void Reset() { checks = 0; failures = 0; }
}
