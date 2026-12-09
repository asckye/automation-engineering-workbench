using System;
using System.Collections.Generic;
using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The project-lifecycle facade (F05) and the portal probe (diagnostics.ReadProbePortalInfo). Port shims: the moved bodies keep the
    // engine member names they used (ARCH-4 plan section 1.2, recipe R2). No native call here. Besides the engine, only this class may
    // replace the session portal (plan section 1.4 row 16); attach, bind and release stay with the engine (Q1).
    public sealed partial class ProjectLifecycleOperations
    {
        private readonly AdapterDomains domains;
        internal ProjectLifecycleOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        // ConnectIsolatedPortal writes the session portal and ownership through the context, as the engine's own shims did.
        private TiaPortal? portal { get => domains.Context.Portal; set => domains.Context.SetPortal(value); }
        private EngineeringProject? project => domains.Context.Project;
#if PROJECT_MULTIUSER
        private Siemens.Engineering.Multiuser.LocalSession? localSession => domains.Context.LocalSession;
#endif
        private bool? ownsPortal { get => domains.Context.OwnsPortal; set => domains.Context.OwnsPortal = value; }
        // Session-owner state: the flag stays an engine field (the process-loss observer reads it, Q13).
        private bool workerStartedPortal { get => domains.Engine.WorkerStartedPortal; set => domains.Engine.WorkerStartedPortal = value; }
        private IPlcBindingView lifecycle => domains.Context.Binding;
        // The per-request ProjectMultiuserAdapter still takes the engine (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Owned by PlcOrganisationOperations since ARCH-4D-3.
        private IPlcOrganisationSession PlcB5Session => domains.PlcOrganisation.PlcB5Session;
        // Owned by EngineeringSteps since ARCH-4B-1.
        private HardwareAddressingReply RunHmiStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject, bool writing = true) => domains.Steps.RunHmiStep(tool, action, requiresProject, writing);
        // Owned by ProjectSecurityOperations since ARCH-4C-4.
        private IDisposable SecurityEditAccess() => domains.ProjectSecurity.SecurityEditAccess();
        // Owned by PlcReadOperations since ARCH-4D-1.
        private string ReadProjectTree() => domains.PlcRead.ReadProjectTree();
        // Still engine members until their domain steps (the session guards stay in the engine; ARCH-4D).
        private void ObservePortal(TiaPortal connection) => domains.Engine.ObservePortal(connection);
        private Dictionary<string, object?>[] PortalDialogRecords() => domains.Engine.PortalDialogRecords();
    }
}
