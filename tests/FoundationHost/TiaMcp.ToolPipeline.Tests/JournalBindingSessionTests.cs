using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaMcp.FoundationHost;
using TiaMcpServer.ModelContextProtocol;
using Xunit;

// A pipeline installs the journal's binding reader for the whole process; a journal line written outside any engine session
// (a worker disconnect after the session ended) records no binding instead of failing the diagnostic write.
[CollectionDefinition(nameof(JournalBindingSessionTests), DisableParallelization = true)]
public sealed class JournalBindingSessionTestsCollection { }

[Collection(nameof(JournalBindingSessionTests))]
public sealed class JournalBindingSessionTests
{
    [Fact]
    public void Journal_line_outside_an_engine_session_records_no_binding_and_writes_no_failure()
    {
        var previousBinding = InvocationJournal.BindingSnapshot;
        var rows = new List<string>();
        var previousError = Console.Error;
        using var errors = new StringWriter();
        try
        {
            using (var worker = new BoundWorker())
            using (new EngineHostPipeline("21", worker, Array.Empty<McpServerTool>())) { }
            Assert.NotNull(InvocationJournal.BindingSnapshot);
            Assert.Null(EngineHostConfiguration.CurrentOrNull);
            InvocationJournal.ConfigureOutput(rows.Add);
            Console.SetError(errors);
            InvocationJournal.WriteRow("outside-session", "worker:Disconnect", "RETURNED");
        }
        finally
        {
            Console.SetError(previousError);
            InvocationJournal.ConfigureOutput(null);
            InvocationJournal.BindingSnapshot = previousBinding;
        }
        Assert.DoesNotContain("DIAGNOSTIC_WRITE_FAILED", errors.ToString(), StringComparison.Ordinal);
        var row = Assert.Single(rows.Select(text => JsonNode.Parse(text)!), line => (string?)line["id"] == "outside-session");
        Assert.Null(row["binding"]);
    }

    private sealed class BoundWorker : IEngineWorker
    {
        public bool Faulted => false;
        public object SessionKey { get; } = new();
        public JsonNode? Binding => new JsonObject { ["identity"] = new JsonObject { ["processId"] = 123 } };
        public JsonObject Snapshot() => new() { ["readiness"] = new JsonObject { ["ready"] = true } };
        public Task<JsonObject> Status(CancellationToken token) => Task.FromResult(Snapshot());
        public Task<JsonObject> Restart(bool confirmed, CancellationToken token) => throw new InvalidOperationException("No restart expected.");
        public Task<IDisposable> Acquire(CancellationToken token) => throw new InvalidOperationException("No lease expected.");
        public Task<EngineReply> Invoke(string id, string name, JsonObject arguments, bool preview, CancellationToken token)
            => throw new InvalidOperationException("No dispatch expected: " + name);
        public void Dispose() { }
    }
}
