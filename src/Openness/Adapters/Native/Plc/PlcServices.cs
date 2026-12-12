#if NET48 && PLC_SAFETY
using System;
using Siemens.Engineering;

namespace TiaMcp.Adapters
{
    // Borrowed engine project. Construction never reads, owns or caches native handles;
    // Hosts share raw operations while retaining their policies.
    public sealed class PlcServices
    {
        // The one borrowed getter: every surface reads the project through this facade per access (ARCH-4D-5c).
        private readonly Func<ProjectBase> project;

        private PlcServices(Func<ProjectBase> project)
        {
            this.project = project;
            PlcProgram = new ProgramSurface(this);
            PlcData = new DataSurface(this);
            WatchTechnology = new WatchTechnologySurface(this);
#if PLC_HARDWARE_CATALOG
            Hardware = new HardwareSurface(this);
#endif
#if PLC_DOCUMENT_EXPORT
            Documents = new DocumentSurface(this);
#endif
#if OPENNESS_VCI_MODERN
            VersionControl = new VersionControlSurface(this);
            PlcBlocks = new BlockSurface(this);
#endif
        }

        private ProjectBase Borrow() => project();

        public static PlcServices Over(Func<ProjectBase> project)
            => new PlcServices(project ?? throw new ArgumentNullException(nameof(project)));

        public ProgramSurface PlcProgram { get; }
        public DataSurface PlcData { get; }
        public WatchTechnologySurface WatchTechnology { get; }

        public sealed class WatchTechnologySurface
        {
            private readonly PlcServices services;
            internal WatchTechnologySurface(PlcServices services) { this.services = services; }
            public ProjectBase CurrentProject => services.Borrow();
        }
#if PLC_HARDWARE_CATALOG
        public HardwareSurface Hardware { get; }

        public sealed class HardwareSurface
        {
            private readonly PlcServices services;
            internal HardwareSurface(PlcServices services) { this.services = services; }
            public ProjectBase CurrentProject => services.Borrow();
        }
#endif
#if PLC_DOCUMENT_EXPORT
        public DocumentSurface Documents { get; }

        public sealed class DocumentSurface
        {
            private readonly PlcServices services;
            internal DocumentSurface(PlcServices services) { this.services = services; }
            public ProjectBase CurrentProject => services.Borrow();
        }
#endif
#if OPENNESS_VCI_MODERN
        public VersionControlSurface VersionControl { get; }
        public BlockSurface PlcBlocks { get; }

        public sealed class BlockSurface
        {
            private readonly PlcServices services;
            internal BlockSurface(PlcServices services) { this.services = services; }
            public ProjectBase CurrentProject => services.Borrow();
        }

        // Borrow the engine's handle at the point of use; the engine retains cache lifetime,
        // refusal policy and serialization on its existing MTA thread.
        public sealed class VersionControlSurface
        {
            private readonly PlcServices services;
            internal VersionControlSurface(PlcServices services) { this.services = services; }
            public ProjectBase CurrentProject => services.Borrow();
            // Use the exact owner already checked against the engine's service cache.
            public global::Siemens.Engineering.VersionControl.VersionControlInterface Acquire(ProjectBase owner)
                => TiaOpenness.Openness.VersionControlPrimitives.Service(owner as IEngineeringServiceProvider);
        }
#endif

        public sealed class ProgramSurface
        {
            private readonly PlcServices services;
            internal ProgramSurface(PlcServices services) { this.services = services; }
            internal ProjectBase CurrentProject => services.Borrow();
        }

        public sealed class DataSurface
        {
            private readonly PlcServices services;
            internal DataSurface(PlcServices services) { this.services = services; }
            internal ProjectBase CurrentProject => services.Borrow();
        }
    }
}
#endif
