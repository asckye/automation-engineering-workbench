using System;
using System.Collections.Generic;
using Siemens.Engineering;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // Session state the engine owns: disposal, disconnect, portal liveness and binding. The context asks for these checks and never changes them.
    internal interface ISessionGate
    {
        public void RequireNotDisposed();
        public void RequireActive();
        public void RequirePortalAlive();
        public void RequireBound();
        // The TiaPortal raised Disposed (managed flag); a lost portal keeps its process-loss path.
        public bool PortalLost { get; }
    }

    // Read-only view of the engine's binding; only the engine records attach, bind and detach.
    internal interface IPlcBindingView
    {
        public int? ProcessId { get; }
        public string? ProjectFile { get; }
        public bool OwnsProject { get; }
        public bool IsLocalSession { get; }
        public void RequireBound();
    }

    // A component whose managed state ends with the current session (binding change, detach, uncertain shutdown).
    internal interface IOpennessSessionObserver
    {
        public void SessionReset();
    }

    internal sealed class SessionResetObserver : IOpennessSessionObserver
    {
        private readonly Action reset;
        internal SessionResetObserver(Action reset) { this.reset = reset ?? throw new ArgumentNullException(nameof(reset)); }
        public void SessionReset() => reset();
    }

    /// <summary>
    /// The native session handles of one engine and the owner-thread gate in front of them.
    /// Handles are read and replaced only on the owner thread; flags without native state can be read from any thread.
    /// </summary>
    internal sealed class OpennessSessionContext
    {
        private readonly ISessionGate gate;
        private readonly List<IOpennessSessionObserver> observers = new List<IOpennessSessionObserver>();
        private readonly List<IOpennessSessionObserver> portalObservers = new List<IOpennessSessionObserver>();
        private TiaPortal? portal;
        private EngineeringProject? project;
        private readonly ProjectClosedState projectClosed = new ProjectClosedState();
#if PROJECT_MULTIUSER
        private Siemens.Engineering.Multiuser.LocalSession? localSession;
#endif

        internal OpennessSessionContext(string releaseKey, int ownerThread, ISessionGate gate, PlcLifecycleState lifecycle)
        {
            ReleaseKey = releaseKey;
            OwnerThread = ownerThread;
            this.gate = gate ?? throw new ArgumentNullException(nameof(gate));
            Binding = new BindingView(lifecycle ?? throw new ArgumentNullException(nameof(lifecycle)));
        }

        internal string ReleaseKey { get; }
        internal int OwnerThread { get; }
        internal IPlcBindingView Binding { get; }
        internal bool? OwnsPortal { get; set; }
        internal bool HasPortal => portal != null;
        internal bool HasProject => project != null;

        internal TiaPortal? Portal { get { RequireOwnerThread(); return portal; } }
        // Releasing or replacing the portal (not setting the same one again) then runs the portal observers in registration order.
        internal void SetPortal(TiaPortal? value)
        {
            RequireOwnerThread();
            var previous = portal;
            portal = value;
            if (!ReferenceEquals(previous, value)) projectClosed.Clear();
            if (previous != null && !ReferenceEquals(previous, value))
                foreach (var observer in portalObservers.ToArray()) observer.SessionReset();
        }
        internal EngineeringProject? Project { get { RequireOwnerThread(); return project; } }
        internal void SetProject(EngineeringProject? value) { RequireOwnerThread(); project = value; projectClosed.Clear(); }

        // ISSUE-29: set when the bound project handle was observed disposed (closed in the TIA UI); a managed flag readable anywhere.
        internal bool ProjectClosed => projectClosed.Closed;

        // After a failure whose cause chain holds EngineeringObjectDisposedException, reads the bound project's Path once.
        internal bool ObserveProjectClosed(Exception cause)
        {
            RequireOwnerThread();
            var bound = project;
            return projectClosed.Observe(cause, bound != null, gate.PortalLost, () => {
                try { _ = bound!.Path; return null; }
                catch (Exception error) { return error; }
            });
        }

        // The failure of a Path read that already happened (the mutation identity gate) is the probe itself.
        internal bool ObserveProjectPathFailure(Exception pathFailure)
        {
            RequireOwnerThread();
            return projectClosed.Observe(pathFailure, project != null, gate.PortalLost, () => pathFailure);
        }
#if PROJECT_MULTIUSER
        internal Siemens.Engineering.Multiuser.LocalSession? LocalSession { get { RequireOwnerThread(); return localSession; } }
        internal void SetLocalSession(Siemens.Engineering.Multiuser.LocalSession? value) { RequireOwnerThread(); localSession = value; }
#endif

        // Gate order: disposed, then disconnect (unless allowed), then the owner thread.
        internal void Check(bool allowDisconnected = false)
        {
            gate.RequireNotDisposed();
            if (!allowDisconnected) gate.RequireActive();
            RequireOwnerThread();
        }

        internal TiaPortal RequirePortal()
        {
            Check(); gate.RequireActive(); gate.RequirePortalAlive(); return portal
                ?? throw new InvalidOperationException("Attach to an explicitly selected TIA process first.");
        }

        internal EngineeringProject RequireProject()
        {
            RequirePortal(); gate.RequireBound();
            if (projectClosed.Closed) throw ProjectClosedState.Refusal();
            return project ?? throw new InvalidOperationException("Bind, open or create an explicit project first.");
        }

        internal bool HasObservers => observers.Count != 0;
        internal void AddObserver(IOpennessSessionObserver observer)
        {
            RequireOwnerThread();
            observers.Add(observer ?? throw new ArgumentNullException(nameof(observer)));
        }

        // ARCH-TAIL-1a: state bound to the portal itself (an open engineering transaction scope) ends only when the portal is released
        // or replaced, never on a session reset that keeps the same portal (project binding, path refresh after SaveAs).
        internal void AddPortalObserver(IOpennessSessionObserver observer)
        {
            RequireOwnerThread();
            portalObservers.Add(observer ?? throw new ArgumentNullException(nameof(observer)));
        }

        // Sequential in registration order; the first exception propagates and later observers do not run.
        internal void ResetObservers()
        {
            RequireOwnerThread();
            foreach (var observer in observers.ToArray()) observer.SessionReset();
        }

        private void RequireOwnerThread() => PlcLifecyclePolicy.RequireOwner(ReleaseKey, OwnerThread);

        private sealed class BindingView : IPlcBindingView
        {
            private readonly PlcLifecycleState state;
            internal BindingView(PlcLifecycleState state) { this.state = state; }
            public int? ProcessId => state.ProcessId;
            public string? ProjectFile => state.ProjectFile;
            public bool OwnsProject => state.OwnsProject;
            public bool IsLocalSession => state.IsLocalSession;
            public void RequireBound() => state.RequireBound();
        }
    }
}
