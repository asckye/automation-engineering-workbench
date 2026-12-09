using System;

namespace TiaMcp.Adapters
{
    // The linked product FoundationWorkerDispatcher binds the domain facades (ARCH-4 recipe R4). This fixture dispatches through
    // its own constructor, so the facades only need their type names; the engine properties are never read.
    public sealed class VersionControlOperations { }
    public sealed class SafetyOperations { }
    public sealed class OnlineOperations { }
    public sealed class OptionalProductOperations { }
    public sealed class EngineeringServicesOperations { }
    public sealed class LibraryOperations { }
    public sealed class HmiOperations { }

    public sealed partial class PlcFoundationEngine
    {
        internal VersionControlOperations VersionControl => throw new NotSupportedException();
        internal SafetyOperations Safety => throw new NotSupportedException();
        internal OnlineOperations Online => throw new NotSupportedException();
        internal OptionalProductOperations OptionalProducts => throw new NotSupportedException();
        internal EngineeringServicesOperations EngineeringServices => throw new NotSupportedException();
        internal LibraryOperations Libraries => throw new NotSupportedException();
        internal HmiOperations Hmi => throw new NotSupportedException();
    }
}
