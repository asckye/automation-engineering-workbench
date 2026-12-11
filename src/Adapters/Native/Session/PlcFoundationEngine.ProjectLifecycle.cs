using System;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters;

// The host-callback receivers of the project-lifecycle facade (ARCH-4 plan Q1): session-owner state stays in the engine, so
// these four methods record attach, bind, path and release here, word for word as they were in ProjectLifecycleOperations.cs.
public sealed partial class PlcFoundationEngine
{
    public void AdoptCreatedProjectLifecycleProcess(int processId, long processStartTicks)
    {
        Check();
        lifecycle.Attached(processId);
        sessionContext.OwnsPortal = true; workerStartedPortal = true;
    }
    public void RefreshProjectLifecyclePath()
    {
        Check();
        string path;
        if (_workerProcessStart != null) { CaptureWorkerSessionBinding(); path = _workerBinding!.ProjectPath; }
        else
            path = sessionContext.Project!.Path.FullName;
        lifecycle.Adopt(new PlcRuntimeState { ProcessId = lifecycle.ProcessId, IsAttached = true,
            ProjectFile = path, OwnsProject = lifecycle.OwnsProject, IsLocalSession = lifecycle.IsLocalSession });
    }
    public void AdoptProjectLifecycleRetrieved(object returned)
    {
        Check();
#if PROJECT_BASE
        sessionContext.SetProject(returned as Siemens.Engineering.ProjectBase);
#else
        sessionContext.SetProject(returned as Siemens.Engineering.Project);
#endif
        if (sessionContext.Project == null) throw new InvalidOperationException("Retrieve returned no project; inspect destination for partial files.");
        if (_workerProcessStart != null)
        {
            CaptureWorkerSessionBinding();
            lifecycle.Bound(_workerBinding!.ProjectPath, true, false);
        }
        else
            lifecycle.Bound(sessionContext.Project.Path.FullName, true, false);
    }
    public void ReleaseProjectLifecycleProject()
    {
        Check();
#if PROJECT_MULTIUSER
        sessionContext.SetLocalSession(null);
#endif
        sessionContext.SetProject(null); lifecycle.Unbound();
        if (_workerProcessStart != null) ClearWorkerSessionBinding();
    }
}
