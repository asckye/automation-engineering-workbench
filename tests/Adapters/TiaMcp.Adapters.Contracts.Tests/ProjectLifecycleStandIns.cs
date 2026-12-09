// Managed stand-ins only; the linked production lifecycle facade runs without Siemens assemblies.
using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // Stand-in ports for the project-lifecycle facade (ARCH-4C-5 moved the linked ProjectLifecycleWorker.cs into
    // ProjectLifecycleOperations). The shims answer from the engine stand-in fields, as the engine members did before;
    // ProjectValidationTree moved here from the engine stand-in, because ProjectAutomationContext.cs is not linked.
    public sealed partial class ProjectLifecycleOperations
    {
        private readonly AdapterDomains domains;
        internal ProjectLifecycleOperations(AdapterDomains domains) => this.domains = domains;

        public Func<string>? ProjectValidationTree { get; set; }
        private void Check(bool allowDisconnected = false) { }
        private string ReleaseKey => domains.Context.ReleaseKey;
        private Siemens.Engineering.TiaPortal? portal { get => domains.Engine.portal; set => domains.Engine.portal = value; }
        private Siemens.Engineering.Project? project => domains.Engine.project;
        private bool ownsPortal { get => domains.Engine.ownsPortal; set => domains.Engine.ownsPortal = value; }
        private bool workerStartedPortal { get => domains.Engine.WorkerStartedPortal; set => domains.Engine.WorkerStartedPortal = value; }
        private IPlcBindingView lifecycle => domains.Context.Binding;
        private PlcFoundationEngine Engine => domains.Engine;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        private PlcFoundationEngine.SecurityPlcSession PlcB5Session => domains.Engine.PlcB5Session;
        private HardwareAddressingReply RunHmiStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject,
            bool writing = true) => domains.Steps.RunHmiStep(tool, action, requiresProject, writing);
        private IDisposable SecurityEditAccess() => domains.ProjectSecurity.SecurityEditAccess();
        private void ObservePortal(Siemens.Engineering.TiaPortal connection) => domains.Engine.ObservePortal(connection);
    }
}
