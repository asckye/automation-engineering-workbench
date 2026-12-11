using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using TiaMcp.Core.Security;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.V4;

namespace TiaMcp.Core.Protocol.Audit
{
    public sealed class AuditStartException : IOException
    {
        public AuditStartException(Exception cause) : base("Write refused because the audit start record could not be written.", cause) { }
    }

    public sealed class AuditInvocation : IDisposable
    {
        private AuditLog? log;
        private readonly string requestId, host, release, tool, actor;
        private readonly AuditInvocation? previous;
        private readonly IDisposable identity;
        private bool completed, requestWritten, started;
        private static readonly AsyncLocal<AuditInvocation?> Current = new AsyncLocal<AuditInvocation?>();
        private static readonly AsyncLocal<AuditLog?> LogOverride = new AsyncLocal<AuditLog?>();
        private static readonly AsyncLocal<int> PreviewDepth = new AsyncLocal<int>();
        private static readonly AsyncLocal<string[]?> Generation = new AsyncLocal<string[]?>();
        public static IDisposable GenerationStep(string planId, string stepId, string runId, string parentRequestId, string? toolHash, string requestId)
        {
            var previous = Generation.Value;
            Generation.Value = new[] { planId, stepId, runId, parentRequestId, toolHash ?? "", requestId };
            var identity = RequestIdentity.Use(requestId);
            return new GenerationScope(() => { identity.Dispose(); Generation.Value = previous; });
        }
        private sealed class GenerationScope : IDisposable
        {
            private readonly Action restore;
            internal GenerationScope(Action restore) { this.restore = restore; }
            public void Dispose() => restore();
        }
        public static bool IsReadOnlyPreview => PreviewDepth.Value > 0;
        public static IDisposable ReadOnlyPreview() => new PreviewScope();
        private sealed class PreviewScope : IDisposable
        {
            private readonly int previous = PreviewDepth.Value;
            internal PreviewScope() { PreviewDepth.Value = previous + 1; }
            public void Dispose() => PreviewDepth.Value = previous;
        }
        private AuditInvocation(AuditLog? log, string requestId, string host, string release, string tool, string actor, bool joinsRequest = true)
        {
            this.log = log; this.requestId = requestId; this.host = host; this.release = release; this.tool = tool; this.actor = actor; previous = Current
                .Value; Current.Value = this; identity = joinsRequest ? RequestIdentity.Use(requestId) : NoIdentity.Instance;
        }
        private sealed class NoIdentity : IDisposable
        {
            internal static readonly NoIdentity Instance = new NoIdentity();
            public void Dispose() { }
        }
        public string RequestId => requestId;
        public static string? CurrentRequestId => RequestIdentity.Current;
        public static AuditLog? CurrentLog => Current.Value?.log ?? LogOverride.Value;
        public static AuditInvocation
            ? Begin(bool write, string host, string release, string tool, string? requestId = null, AuditLog? log = null, string? actor = null)
        {
            if (!write || PreviewDepth.Value > 0) return null;
            return new AuditInvocation(log ?? CurrentLog, requestId ?? RequestIdentity.Current ?? Guid.NewGuid().ToString("N"), host, release, tool,
                actor ?? ActorScope.Actor);
        }
        // A wrapper record around a tool that audits its own request: it has its own id and does not become the ambient request,
        // so the tool inside keeps the caller's request id (a batch item or a forwarded call).
        public static AuditInvocation? BeginWrapper(bool write, string host, string release, string tool)
        {
            if (!write || PreviewDepth.Value > 0) return null;
            return new AuditInvocation(CurrentLog, Guid.NewGuid().ToString("N"), host, release, tool, ActorScope.Actor, joinsRequest: false);
        }
        public static IDisposable UseLog(AuditLog log)
        {
            var previous = LogOverride.Value;
            LogOverride.Value = log ?? throw new ArgumentNullException(nameof(log));
            return new LogScope(previous);
        }
        private sealed class LogScope : IDisposable
        {
            private readonly AuditLog? previous;
            private bool disposed;
            internal LogScope(AuditLog? previous) { this.previous = previous; }
            public void Dispose() { if (!disposed) { disposed = true; LogOverride.Value = previous; } }
        }
        public void RecordRequest(string? planHash = null)
        {
            if (requestWritten) return;
            requestWritten = true;
            Emit("request", planHash: planHash);
        }
        public static void RecordCurrentRequest(string? planHash = null) { if (PreviewDepth.Value == 0) Current.Value?.RecordRequest(planHash); }
        public void Start()
        {
            if (started || completed) return;
            RecordRequest(); Emit("start"); started = true;
        }
        public static void StartCurrent() { if (PreviewDepth.Value == 0) Current.Value?.Start(); }
        public void Complete(string? json)
        {
            string outcome = "unknown";
            Stages? stages = null;
            try
            {
                if (json != null)
                    using (var document = JsonDocument.Parse(json))
                    {
                        var root = document.RootElement;
                        if (root.TryGetProperty("schemaVersion", out var schema) && schema.GetInt32() == 4 && root.TryGetProperty("meta", out var meta)
                            && meta.TryGetProperty("outcome", out var value) && value.ValueKind == JsonValueKind.String)
                        {
                            outcome = value.GetString()!;
                            if (meta.TryGetProperty("stages", out var evidence)) stages = V4Json.Deserialize<Stages>(evidence.GetRawText());
                        }
                    }
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException || ex is FormatException || ex is ArgumentException)
            { Trace.TraceInformation("Audit result has no readable V4 outcome: " + ex.GetType().Name); }
            if (outcome != "succeeded" && outcome != "rejected-before-operation" && outcome != "failed" && outcome != "read-failed" && outcome != "partial"
                    && outcome != "unknown")
                outcome = "unknown";
            RecordRequest(); End(outcome, stages);
        }
        public void End(string outcome, Stages? stages = null)
        {
            if (completed) return;
            RecordRequest(); completed = true; Emit("end", outcome, stages: stages);
        }
        private void Emit(string kind, string? outcome = null, string? planHash = null, Stages? stages = null)
        {
            try
            {
                var generation = Generation.Value;
                string? recordedHash = generation == null ? planHash : kind == "request" && generation[4].Length != 0 ? generation[4] : null;
                (log ??= AuditLog.Current).Append(kind, requestId, host, release, tool, outcome, recordedHash, actor: actor,
                    planId: generation?[0], stepId: generation?[1], runId: generation?[2], parentRequestId: generation?[3], stages: stages);
            }
            catch (Exception ex)
            {
                ReportFailure(ex);
                if (kind == "start") throw new AuditStartException(ex);
            }
        }
        private static void ReportFailure(Exception ex)
            => DataLocations.ReportFailure("DIAGNOSTIC_WRITE_FAILED", ex);
        public void Dispose()
        {
            End("unknown");
            if (ReferenceEquals(Current.Value, this)) Current.Value = previous;
            identity.Dispose();
        }
    }
}
