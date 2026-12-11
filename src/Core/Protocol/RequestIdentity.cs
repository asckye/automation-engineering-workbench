using System;
using System.Threading;

namespace TiaMcp.Core.Protocol
{
    // The one ambient "current request id" of a host process. Audit, call journal, approval, worker requests,
    // native failure diagnostics and meta.requestId all read it; their scopes set it and restore it on dispose.
    // Adapters and PLC workers do not reference this library and keep their own journal id (the worker gets it from the request).
    public static class RequestIdentity
    {
        private static readonly AsyncLocal<string?> Ambient = new AsyncLocal<string?>();

        public static string? Current => Ambient.Value;

        public static IDisposable Use(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("A request id is required.", nameof(id));
            var previous = Ambient.Value;
            Ambient.Value = id;
            return new Scope(previous);
        }

        // For the journal writers that set the id for the rest of the current flow without a scope (call BEFORE rows and the
        // lazily created correlation id). Everything else uses Use.
        public static void Replace(string? id) => Ambient.Value = id;

        private sealed class Scope : IDisposable
        {
            private readonly string? previous;
            private bool disposed;
            internal Scope(string? previous) { this.previous = previous; }
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                Ambient.Value = previous;
            }
        }
    }
}
