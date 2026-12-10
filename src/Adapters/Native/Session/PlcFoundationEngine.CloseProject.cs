using System;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters
{
    public sealed partial class PlcFoundationEngine
    {
        private sealed class PrimaryProjectCloseResult : PlcMutationResult
        {
            public bool IsModified { get; set; }
            public bool DiscardChanges { get; set; }
            public string PlanHash { get; set; } = "";
        }

        public PlcMutationResult CloseProject(bool dryRun = true, string secondaryProjectFile = "", bool discardChanges = false,
            string expectedPlanHash = "", bool bindingOwnedByCaller = false, bool confirm = false, string expectedProjectFile = "")
        {
            if (secondaryProjectFile.Length > 0)
            {
                if (discardChanges)
                    throw new AdapterPreconditionException("Discard is available only for a primary project.", "secondaryProjectFile", false);
                return CloseSecondaryProject(secondaryProjectFile, dryRun);
            }
            RequireSecondaryClosed("CloseProject");
            PlcLifecyclePolicy.RequireLocalSessionExecution(lifecycle.IsLocalSession, dryRun);
            var target = Project();
            bool modified = target.IsModified;
            lifecycle.RequireClose(modified, discardChanges, sessionContext.OwnsPortal == true && workerStartedPortal && bindingOwnedByCaller);
            string file = target.Path.FullName;
            string planHash = MutationIdentityPolicy.ClosePlanHash(file, modified, discardChanges, lifecycle.ProcessId);
            if (!dryRun)
            {
                if (discardChanges)
                    MutationIdentityPolicy.RequireConfirmedProject(confirm, expectedProjectFile, file);
                if ((discardChanges || expectedPlanHash.Length > 0) && !string.Equals(expectedPlanHash, planHash, StringComparison.Ordinal))
                    throw new AdapterPreconditionException("Preview CloseProject again with the same project, modified state and discardChanges.",
                        "expectedPlanHash", false);
#if PROJECT_MULTIUSER
                if (sessionContext.LocalSession != null) { sessionContext.LocalSession.Close(); sessionContext.SetLocalSession(null); } else
#endif
                    ((Project)target).Close();
                bool stillOpen;
                try { stillOpen = discardChanges && sessionContext.Portal!.Projects.Any(open => string.Equals(open.Path.FullName, file,
                    StringComparison.OrdinalIgnoreCase)); }
                catch
                {
                    // Close returned. The old handle cannot establish the current project's identity.
                    ReleaseProjectLifecycleProject();
                    throw;
                }
                if (stillOpen)
                    throw new IOException("Project.Close returned but the project is still listed. Inspect GetProjectInfo before repeating the call.");
                sessionContext.SetProject(null);
                lifecycle.Unbound();
            }
            return new PrimaryProjectCloseResult { Operation = "CloseProject", Executed = !dryRun, ProjectFile = file,
                IsModified = modified, DiscardChanges = discardChanges, PlanHash = planHash };
        }
    }
}
