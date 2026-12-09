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
        // ARCH-4D-5c: WorkerFamilyCallbacks, ProjectSelection and UnifiedWorker.Dispatch read and reset the HMI read fault.
        private Dictionary<string, object?>? hmiReadFault { get => domains.Steps.hmiReadFault; set => domains.Steps.hmiReadFault = value; }

        // ARCH-4D-5c: called as PlcFoundationEngine.X by HardwareGroupCreation, HardwareGroupOperations, CertificateAdapter and
        // UnifiedExchangeLogic, and unqualified by HardwareLegacyWrites.Scalars.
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

        // ARCH-4D-5b: the Hardware, Hmi, Library and Plc partials reach the shared PLC session under this name (EngineeringServicesOperations
        // declares the accessor since ARCH-4C-1).
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // ARCH-4D-5c: the Library partials, NativeCrashProbeAdapter, PlcB5TypeDocuments and the per-request HmiSession, OptionalSession
        // and LegacyOptionalAdapter call these (owned by EngineeringServicesOperations since ARCH-4C-1).
        internal object ExactOpenEngineeringLibrary(string libraryName) => domains.EngineeringServices.ExactOpenEngineeringLibrary(libraryName);
        // ARCH-4C-2: the Library partials.
        private Dictionary<string, object?> EngineeringLibraryRef(object library) => domains.EngineeringServices.EngineeringLibraryRef(library);
        // ARCH-4C-2: LibraryPrimitives.
        private object? ResolveReflectionObject(string objectKind, string objectPath, string softwarePath, bool write)
            => domains.EngineeringServices.ResolveReflectionObject(objectKind, objectPath, softwarePath, write);
        // ARCH-4D-5c: HardwareNetworkPrimitives and WorkerSessionCallbacks.
        internal bool HasEngineeringTransaction => domains.EngineeringServices.HasEngineeringTransaction;
        // ARCH-4C-3: HmiWorker and UnifiedWorker read it; WorkerFamilyCallbacks sets it on the facade.
        internal Func<Exception, PlcSoftwareFailure>? EngineeringReflectionFailure => domains.EngineeringServices.EngineeringReflectionFailure;
    }
}
