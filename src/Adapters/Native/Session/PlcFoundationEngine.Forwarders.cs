using System;
using System.Collections.Generic;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // Transitional forwarders to members that moved out of the engine (ARCH-4 plan section 1.2, recipe R5). Same names and
    // signatures as the moved members; no native call. ARCH-4D-5c deletes this file once every caller reaches the owner.
    public sealed partial class PlcFoundationEngine
    {
        // ARCH-4D-5c: host callbacks set by WorkerFamilyCallbacks and the Adapters.Contracts tests (owned by EngineeringSteps).
        public Func<string, Func<Dictionary<string, object?>, string>, HardwareAddressingReply>? EngineeringStep
        { get => domains.Steps.EngineeringStep; set => domains.Steps.EngineeringStep = value; }
        // ARCH-4D-5c: as above.
        public Func<string, bool, Func<Dictionary<string, object?>, string>, HardwareAddressingReply>? EngineeringServicesStep
        { get => domains.Steps.EngineeringServicesStep; set => domains.Steps.EngineeringServicesStep = value; }
        // ARCH-4D-5c: as above.
        public Func<string, object>? ResolveEngineeringHmiSoftware
        { get => domains.Steps.ResolveEngineeringHmiSoftware; set => domains.Steps.ResolveEngineeringHmiSoftware = value; }
        // ARCH-4D-5c: as above.
        public Action<Dictionary<string, object?>>? HmiReadFault { get => domains.Steps.HmiReadFault; set => domains.Steps.HmiReadFault = value; }
        // ARCH-4D-5c: as above.
        public Func<Dictionary<string, object?>?>? ReadEngineeringHmiReadFault
        { get => domains.Steps.ReadEngineeringHmiReadFault; set => domains.Steps.ReadEngineeringHmiReadFault = value; }
        // ARCH-4D-5c: as above.
        public Action<string, string>? WriteEngineeringHmiTrace
        { get => domains.Steps.WriteEngineeringHmiTrace; set => domains.Steps.WriteEngineeringHmiTrace = value; }

        // ARCH-4D-5c: the per-request session classes that still take the engine (HmiSession, ProjectProtection and others) call these.
        internal HardwareAddressingReply RunHmiStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject, bool writing = true)
            => domains.Steps.RunHmiStep(tool, action, requiresProject, writing);
        // ARCH-4D-5c: as above.
        internal void RecordHmiFault(Dictionary<string, object?> meta) => domains.Steps.RecordHmiFault(meta);

        // ARCH-4D-5c: engine partials that still call the step runners; PlcSessionPort.RunHmiStepTool reaches RunHardwareAddressStep.
        private HardwareAddressingReply RunHmiStepCore(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject,
            bool writing = true) => domains.Steps.RunHmiStepCore(tool, action, requiresProject, writing);
        // ARCH-4D-5c: as above (WorkerFamilyCallbacks sets HmiReadFault to it).
        private void RecordHmiFaultCore(Dictionary<string, object?> meta) => domains.Steps.RecordHmiFaultCore(meta);
        // ARCH-4D-5c: as above.
        internal HardwareAddressingReply RunHardwareAddressStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject = true,
            bool writing = true) => domains.Steps.RunHardwareAddressStep(tool, action, requiresProject, writing);
        // ARCH-4D-5c: as above.
        private HardwareAddressingReply RunEngineeringServicesStep(string tool, Func<Dictionary<string, object?>, string> action, bool requiresProject = true)
            => domains.Steps.RunEngineeringServicesStep(tool, action, requiresProject);
        // ARCH-4D-5c: WorkerFamilyCallbacks reads and resets the HMI read fault.
        private Dictionary<string, object?>? hmiReadFault { get => domains.Steps.hmiReadFault; set => domains.Steps.hmiReadFault = value; }

        // ARCH-4D-5c: called as PlcFoundationEngine.X by HardwareGroupCreation, HardwareGroupOperations, CertificateAdapter and
        // UnifiedExchangeLogic (HardwareLegacyWrites.Scalars reaches EngineeringSteps through its port shim since ARCH-4D-5a).
        internal static Dictionary<string, object?> HardwareStepMeta(DateTime? timestamp, bool success)
            => EngineeringSteps.HardwareStepMeta(timestamp, success);
        // ARCH-4D-5c: as above.
        internal static T ReadCertificateTemplate<T>(Dictionary<string, object?> meta, Func<T> read,
            Func<string?> firmware, Func<bool> globalStore, Func<int> count)
            => EngineeringSteps.ReadCertificateTemplate(meta, read, firmware, globalStore, count);
        // ARCH-4D-5c: as above.
        internal static void RecordEngineeringDetails(Siemens.Engineering.EngineeringException engineering,
            Dictionary<string, object?> meta, List<string?> messages) => EngineeringSteps.RecordEngineeringDetails(engineering, meta, messages);

        // ARCH-4D-5b: OptionalProductSession reaches the Hardware partial through this (moved here from OptionalProductWorker.cs).
        internal T OptionalHardwareUtility<T>(string identifier) where T : Siemens.Engineering.HW.Utilities.HardwareUtility
            => HardwareRequireUtility<T>(identifier);

        // ARCH-4D-5b: the Hardware and Plc partials and WorkerFamilyCallbacks reach the shared PLC session under this name
        // (EngineeringServicesOperations declares the accessor since ARCH-4C-1).
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // ARCH-4D-5c: NativeCrashProbeAdapter, PlcB5TypeDocuments and the per-request HmiSession, OptionalSession and
        // LegacyOptionalAdapter call this (owned by EngineeringServicesOperations since ARCH-4C-1).
        internal object ExactOpenEngineeringLibrary(string libraryName) => domains.EngineeringServices.ExactOpenEngineeringLibrary(libraryName);
        // ARCH-4D-5c: HardwareNetworkPrimitives and WorkerSessionCallbacks.
        internal bool HasEngineeringTransaction => domains.EngineeringServices.HasEngineeringTransaction;

        // ARCH-4D-5c: the per-request HmiSession reads it (owned by HmiOperations since ARCH-4C-3, like every member below).
        internal Func<object?>? HmiBindingIdentity => domains.Hmi.HmiBindingIdentity;
        // ARCH-4D-5c: the per-request HmiSession, OptionalSession and LegacyOptionalAdapter.
        internal object HmiLibraryFolder(object library, string path, string root) => domains.Hmi.HmiLibraryFolder(library, path, root);
        // ARCH-4D-5c: HmiSession calls it as PlcFoundationEngine.DefaultHmiSoftware.
        internal static object DefaultHmiSoftware(IPlcOrganisationSession session, string path) => HmiOperations.DefaultHmiSoftware(session, path);
        // ARCH-4D-5c: ImportProjectLifecycleSeedHmi in WorkerSessionCallbacks (SeedReferenceHmi reaches HmiOperations since ARCH-4D-3).
        internal HmiReply ExecuteHmi(HmiRequest request, bool dryRun = true) => domains.Hmi.ExecuteHmi(request, dryRun);
        // ARCH-4D-5c: the per-request UnifiedHmiSession.
        internal Func<Type, string, Dictionary<string, object?>?>? UnifiedPropertyAdmission => domains.Hmi.UnifiedPropertyAdmission;
        // ARCH-4D-5c: as above.
        internal Siemens.Engineering.HW.DeviceItem? UnifiedHmiDeviceItem(string path) => domains.Hmi.UnifiedHmiDeviceItem(path);
        // ARCH-4D-5c: as above.
        internal void FillUnifiedHmiPartnerNetworkInfo(Siemens.Engineering.HW.DeviceItem root,
            TiaMcp.Adapters.Native.Hmi.UnifiedHmiPlcPartnerInfo info) => domains.Hmi.FillUnifiedHmiPartnerNetworkInfo(root, info);
#if HMI_UNIFIED
        // ARCH-4D-5c: the per-request UnifiedSession.
        internal IPlcOrganisationSession UnifiedPlcSession => domains.Hmi.UnifiedPlcSession;
        // ARCH-4D-5c: as above.
        internal object? UnifiedReadFault => domains.Hmi.UnifiedReadFault;
        // ARCH-4D-5c: as above.
        internal TiaMcp.Adapters.Native.Hmi.MigrationPages UnifiedPages => domains.Hmi.UnifiedPages;
#endif

        // ARCH-4D-5c: the per-request OptionalSession and LegacyOptionalAdapter call these (owned by OptionalEngineeringOperations
        // since ARCH-4C-4, like every member in this group).
        internal object OptionalHmiScreen(string software, string screen) => domains.OptionalEngineering.OptionalHmiScreen(software, screen);
        // ARCH-4D-5c: as above.
        internal Siemens.Engineering.Library.Types.LibraryType OptionalLibraryType(object library, string path)
            => domains.OptionalEngineering.OptionalLibraryType(library, path);
        // ARCH-4D-5c: as above.
        internal Siemens.Engineering.Library.Types.LibraryTypeVersion OptionalTypeVersion(Siemens.Engineering.Library.Types.LibraryType type,
            string version) => domains.OptionalEngineering.OptionalTypeVersion(type, version);
        // ARCH-4D-5c: as above.
        internal string OptionalLibraryPath(object value, string root) => domains.OptionalEngineering.OptionalLibraryPath(value, root);
        // ARCH-4D-5c: as above.
        internal object? OptionalMultilingual(Siemens.Engineering.MultilingualText text) => domains.OptionalEngineering.OptionalMultilingual(text);
        // ARCH-4D-5c: as above.
        internal object OptionalTechnology(string software, string path, bool writing)
            => domains.OptionalEngineering.OptionalTechnology(software, path, writing);

        // ARCH-4D-5c: the per-request SecuritySession, PutGetAccess and OptionalProductSession call these (owned by
        // ProjectSecurityOperations since ARCH-4C-4, like every member in this group).
#if PLC_SAFETY
        internal Siemens.Engineering.ProjectBase? SecurityProject => domains.ProjectSecurity.SecurityProject;
#else
        internal Siemens.Engineering.Project? SecurityProject => domains.ProjectSecurity.SecurityProject;
#endif
        // ARCH-4D-5c: as above.
        internal T SecurityHardwareService<T>(Siemens.Engineering.HW.HardwareObject owner, string parameter)
            where T : class, Siemens.Engineering.IEngineeringService => domains.ProjectSecurity.SecurityHardwareService<T>(owner, parameter);
        // ARCH-4D-5c: as above.
        internal object? SecurityFindOnFresh(Func<object> composition, string name, Dictionary<string, object?> meta, string phase)
            => domains.ProjectSecurity.SecurityFindOnFresh(composition, name, meta, phase);
        // ARCH-4D-5c: as above.
        internal int? SecurityCountOnFresh(Func<object> composition, Dictionary<string, object?> meta, string key)
            => domains.ProjectSecurity.SecurityCountOnFresh(composition, meta, key);
        // ARCH-4D-5c: as above.
        internal IDisposable SecurityEditAccess() => domains.ProjectSecurity.SecurityEditAccess();
        // ARCH-4D-5c: as above.
        internal Siemens.Engineering.HW.Device? SecurityLegacyDevice(string path) => domains.ProjectSecurity.SecurityLegacyDevice(path);
        // ARCH-4D-5c: as above.
        internal SecurityResult RunSecurityStep(string tool, Func<TiaMcp.Adapters.Native.Hmi.HmiObject, string> action)
            => domains.ProjectSecurity.RunSecurityStep(tool, action);

        // ARCH-4D-5c: the per-request ProjectMultiuserAdapter and OptionalProductSession call these (owned by ProjectLifecycleOperations
        // since ARCH-4C-5, like every member in this group).
        internal Siemens.Engineering.TiaPortal? ProjectPortal => domains.ProjectLifecycle.ProjectPortal;
#if PROJECT_MULTIUSER
        // ARCH-4D-5c: as above.
        internal Siemens.Engineering.Multiuser.LocalSession? ProjectLocalSession => domains.ProjectLifecycle.ProjectLocalSession;
#endif
        // ARCH-4D-5c: as above.
        internal void ProjectReleaseBinding() => domains.ProjectLifecycle.ProjectReleaseBinding();
        // ARCH-4D-5c: as above.
        internal SecurityResult RunProjectLifecycleStep(string tool, Func<TiaMcp.Adapters.Native.Hmi.HmiObject, string> action, bool requiresProject = true)
            => domains.ProjectLifecycle.RunProjectLifecycleStep(tool, action, requiresProject);
        // ARCH-4D-5c: OpenProject (PlcFoundationEngine.Project.cs) and PlcSecondaryProjects call it unqualified.
        private static UmacLogin UmacCredentialsFor(string userName, string password, string userType, string parameter)
            => ProjectLifecycleOperations.UmacCredentialsFor(userName, password, userType, parameter);
    }
}
