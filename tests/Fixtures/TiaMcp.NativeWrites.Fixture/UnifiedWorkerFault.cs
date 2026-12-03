using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;

namespace TiaMcp.Adapters.Native.Hmi
{
    internal sealed class UnifiedSession : DynSession
    {
        internal UnifiedSession(PlcFoundationEngine engine, bool dryRun) { }
        internal bool MayHaveChanged => Meta["mayHaveChanged"] is true;
    }
}

namespace TiaMcp.Adapters
{
    public sealed partial class PlcFoundationEngine
    {
        public string ReleaseKey => "21";
        private void Check() { }
        private PlcFoundationEngine EngineeringPlcSession => this;
        private string SerializeEvidence(Dictionary<string, object?> values) => "{}";
        private void RecordExportFailure(Exception error) { }
        private string UnifiedHmiToken(string scope, Dictionary<string, object?> content) => "fixture";
        private Action<string, string>? WriteEngineeringHmiTrace => null;
        private Func<Exception, PlcSoftwareFailure>? EngineeringReflectionFailure => null;

        private static object DispatchUnified(UnifiedRequest request, UnifiedSession session)
        {
            if (request.Operation != "ManageUnifiedDynamization") throw new ArgumentException(request.Operation);
            new UnifiedUiModelAdapter(session).ManageUnifiedDynamization(request.SoftwarePath, request.ObjectPathJson, request.PropertyName,
                request.Action, request.DynamizationKind, request.PropertiesJson, request.MappingEntriesJson, request.ConfirmDelete, request.DryRun);
            var created = session.Dynamizations.Single();
            throw new IOException("Lost reply after creating " + created.PropertyName);
        }
    }
}
