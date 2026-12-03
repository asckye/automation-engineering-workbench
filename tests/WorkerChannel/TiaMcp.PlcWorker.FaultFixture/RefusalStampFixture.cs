extern alias nativewrites;
using System;
using System.IO;
using System.Text.Json.Nodes;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;
using TiaMcp.Adapters.Reflection;
using TiaMcp.PlcWorker;

internal static class RefusalStampFixture
{
    public sealed class Methods
    {
        public void SetValue(int value) => throw new InvalidOperationException("Unexpected invocation.");
        public void SetValue(long value) => throw new InvalidOperationException("Unexpected invocation.");
    }

    internal static string Reply(string method, JsonObject script, string arguments)
    {
        if (script["reply"] is JsonObject reply) return reply.ToJsonString();
        string scenario = (string)script["scenario"]!;
        if (method.EndsWith(".ExecuteOpennessReflection", StringComparison.Ordinal))
        {
            var reflection = new OpennessReflection(new ReflectionSession((_, _, _, _) => new Methods(), () => null));
            var observation = reflection.InvokeObject("device", "PLC", scenario, new[] { new HardwareScalar { Kind = "int", Text = "1" } }, allowWrite: true);
            return WorkerJson.Serialize(new OpennessReflectionReply { Observation = observation });
        }
        if (method.EndsWith(".ExecuteUnified", StringComparison.Ordinal) && scenario == "after-dynamization-write")
        {
            var request = System.Text.Json.JsonSerializer.Deserialize<UnifiedRequest>(JsonNode.Parse(arguments)!["request"]!.ToJsonString())!;
            return WorkerJson.Serialize(new nativewrites::TiaMcp.Adapters.PlcFoundationEngine().ExecuteUnified(request, request.DryRun));
        }
        if (method.EndsWith(".ExecuteHmi", StringComparison.Ordinal))
        {
            int dispatches = 0;
            var batch = HmiExchangeAdapter.ImportFiles((string)script["directory"]!, "", _ => {
                if (scenario == "issued") dispatches++;
                throw new InvalidOperationException("Import refused.");
            }, true, () => scenario == "no-project", () => dispatches);
            return WorkerJson.Serialize(new HmiReply { Value = batch, MayHaveChanged = dispatches != 0, OutcomeUnknown = dispatches != 0 });
        }
        throw new InvalidOperationException("Unexpected refusal fixture method " + method);
    }
}
