using ModelContextProtocol.Server;
using System;
using System.Linq;
using System.Reflection;

internal static class SessionToolChecks
{
    internal static void Run(Assembly server, Action<bool, string> check)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        foreach (var nameOfType in new[] { "ProjectLifecycleSessionTools", "ProjectLifecycleProjectTools" })
        {
            var portedType = server.GetType("TiaMcp.ToolPipeline.ModelContextProtocol." + nameOfType, true)!;
            var methods = portedType.GetMethods(all).Where(method => method.GetCustomAttribute<McpServerToolAttribute>() != null);
            foreach (var method in methods)
            {
                bool ported = method.DeclaringType == portedType;
                var name = method.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
                check(((System.Collections.Generic.IReadOnlyDictionary<string, string>)Program.FindServerType(server, "TiaMcp.Logic.ModelContextProtocol.ToolExecution").GetField("Table", all)!.GetValue(null)!)[name] == (ported ? "foundation" : "worker"), name + " retains its execution owner");
            }
        }
    }
}
