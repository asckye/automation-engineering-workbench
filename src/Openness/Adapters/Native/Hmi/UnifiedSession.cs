#if HMI_UNIFIED
using System;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters.Native.Hmi
{
    internal sealed class UnifiedSession : IUnifiedSession
    {
        private readonly AdapterDomains domains;
        private readonly HmiSession hmi;
        internal UnifiedSession(AdapterDomains domains, bool readOnly)
        {
            this.domains = domains;
            hmi = new HmiSession(domains, domains.Hmi.UnifiedPlcSession, new HmiRequest { DryRun = readOnly });
        }
        internal bool MayHaveChanged => hmi.MayHaveChanged;
        public object? CurrentProject => domains.Hmi.UnifiedPlcSession.CurrentProject;
        public object ResolveHmiSoftwareOrThrow(string path) => hmi.ResolveHmiSoftwareOrThrow(path);
        public object ExactUnifiedRoot(string path) => hmi.ExactUnifiedRoot(path);
        public object ExactPlantViews()
        {
            var project = domains.Hmi.UnifiedPlcSession.CurrentProject!;
#if HMI_CPM_PROVIDER
            return project.GetService<Siemens.Engineering.HmiUnified.Cpm.PlantViewsProvider>()?.PlantViews
                ?? throw new NotSupportedException("Project does not expose PlantViewsProvider; check installed Unified/CPM capability.");
#else
            return project.PlantViews;
#endif
        }
        public IDisposable AcquireHmiEditAccess() => hmi.AcquireHmiEditAccess();
        public HmiMessage RunHmiStepTool(string tool, Func<HmiObject, string> action, bool requiresProject = true)
            => hmi.RunHmiStepTool(tool, action, requiresProject);
        public void RecordHmiReadFault(HmiObject meta) => hmi.RecordHmiReadFault(meta);
        public object? HmiReadFault => domains.Hmi.UnifiedReadFault;
        public MigrationPages MigrationPages => domains.Hmi.UnifiedPages;
        public string UnifiedCollection(string category) => category switch
        {
            "alarmClasses" => "AlarmClasses", "discreteAlarms" => "DiscreteAlarms", "analogAlarms" => "AnalogAlarms",
            "alarmLogs" => "AlarmLogs", "dataLogs" => "DataLogs", "textLists" => "HmiTextLists", "graphicLists" => "HmiGraphicLists",
            "systemTags" => "SystemTags", "systemTextLists" => "HmiSystemTextLists", "auditTrails" => "AuditTrails", "opcUaAlarmTypes" => "OpcUaAlarmTypes",
            "connections" => "Connections", "tagTables" => "TagTables",
            _ => throw new ArgumentException("Unknown Unified collection category.")
        };
    }
}
#endif
