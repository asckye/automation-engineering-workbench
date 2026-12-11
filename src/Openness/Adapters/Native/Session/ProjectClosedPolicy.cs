using System;
using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Shared;

namespace TiaMcp.Adapters
{
    // ISSUE-29: Openness raises no event when the user closes the bound project in the TIA UI; the handle only throws
    // EngineeringObjectDisposedException from then on. A disposed failure also happens legitimately for a sub-object, so the
    // decision probes the bound project handle once after such a failure: only a project handle that is itself disposed marks the
    // binding closed. Managed state only; the caller supplies the probe and runs it on the owner thread.
    internal sealed class ProjectClosedState
    {
        internal bool Closed { get; private set; }

        internal static bool IsDisposed(Exception? error)
        {
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (cause is EngineeringObjectDisposedException) return true;
            return false;
        }

        // The probe returns the exception of one read of the bound project's Path, or null when the read succeeded.
        internal bool Observe(Exception cause, bool hasProject, bool portalLost, Func<Exception?> probe)
        {
            if (!hasProject || portalLost || !IsDisposed(cause)) return false;
            if (!IsDisposed(probe())) return false;
            Closed = true;
            return true;
        }

        internal void Clear() => Closed = false;

        internal static AdapterPreconditionException Refusal()
            => AdapterPreconditionException.Failed(SessionBehavior.ProjectClosed, SessionBehavior.ProjectClosedCondition, null);

        // The mutation identity gate's own Path read is the probe: a disposed failure there is observed without another native call.
        internal static string ReadProjectFile(Func<string> read, Func<Exception, bool> observeReadFailure)
        {
            try { return read(); }
            catch (Exception error) when (observeReadFailure(error)) { throw Refusal(); }
        }
    }
}
