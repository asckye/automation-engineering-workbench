using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters
{
    // Stand-in for the engineering-services facade (src/Adapters/Native/Engineering/EngineeringServicesWorker.cs and the four other
    // files moved in ARCH-4C-1). The host callbacks and lookup paths that the linked WorkerFamilyCallbacks.cs sets, the transaction
    // flag and ambient access that the linked HardwareNetworkPrimitives.cs and WorkerSessionCallbacks.cs read, moved here from the
    // engine stand-ins; the members the linked engine forwarders reach and these tests never call throw.
    public sealed partial class EngineeringServicesOperations
    {
        internal EngineeringServicesOperations(AdapterDomains domains) { }
        public Func<string, string, bool, object?>? ResolveEngineeringUnifiedScripts { get; set; }
        public Func<Exception, PlcSoftwareFailure>? EngineeringReflectionFailure { get; set; }
        public Func<object, object?>? RenderEngineeringReflectionValue { get; set; }
        public Action<string?>? UpdateEngineeringReflectionLookupPaths { get; set; }
        public Func<string?>? EngineeringReflectionLookupPaths { get; set; }
        internal string? reflectionLookupPaths;
        public bool HasEngineeringTransaction { get; set; }
        // The session-reset observer that the linked WorkerFamilyCallbacks.cs registers (the real body drops the three scope fields).
        internal void ForgetEngineeringTransaction() => HasEngineeringTransaction = false;
        internal sealed class EngineeringAmbientAccess : IDisposable { public void Dispose() { } }
        public object ExactOpenEngineeringLibrary(string libraryName) => throw new NotSupportedException();
        internal Dictionary<string, object?> EngineeringLibraryRef(object library) => throw new NotSupportedException();
        internal object? ResolveReflectionObject(string objectKind, string objectPath, string softwarePath, bool write)
            => throw new NotSupportedException();
    }
}
