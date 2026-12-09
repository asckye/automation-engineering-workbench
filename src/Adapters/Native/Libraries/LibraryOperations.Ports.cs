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
    // The library facade (F23). Port shims: the moved bodies keep the engine member names they used (ARCH-4 plan section 1.2,
    // recipe R2). No native call here.
    public sealed partial class LibraryOperations
    {
        private readonly AdapterDomains domains;
        internal LibraryOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private EngineeringProject Project() => domains.Context.RequireProject();
        private string ReleaseKey => domains.Context.ReleaseKey;
        private TiaPortal? portal => domains.Context.Portal;
        private EngineeringProject? project => domains.Context.Project;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        private HardwareAddressingReply RunEngineeringServicesStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject = true) => domains.Steps.RunEngineeringServicesStep(tool, action, requiresProject);
        // Owned by EngineeringServicesOperations since ARCH-4C-1.
        private object ExactOpenEngineeringLibrary(string libraryName) => domains.EngineeringServices.ExactOpenEngineeringLibrary(libraryName);
        private Dictionary<string, object?> EngineeringLibraryRef(object library) => domains.EngineeringServices.EngineeringLibraryRef(library);
        private object? ResolveReflectionObject(string objectKind, string objectPath, string softwarePath, bool write)
            => domains.EngineeringServices.ResolveReflectionObject(objectKind, objectPath, softwarePath, write);
        // Owned by HardwareNetworkOperations since ARCH-4D-4.
        private IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        // Still engine members until their domain steps (ARCH-4D-5a/b Hardware).
        private bool HardwareProjectMissing() => domains.Engine.HardwareProjectMissing();
        // DefaultHmiSoftware is owned by HmiOperations since ARCH-4C-3, ResolveEngineeringHmiSoftware by EngineeringSteps.
        private static object DefaultHmiSoftware(IPlcOrganisationSession session, string path) => HmiOperations.DefaultHmiSoftware(session, path);
        private Func<string, object>? ResolveEngineeringHmiSoftware => domains.Steps.ResolveEngineeringHmiSoftware;
        // Engine statics until ARCH-4D-5a/b Hardware.
        private static object? TryGetPropertyValue(object obj, params string[] propertyNames)
            => PlcFoundationEngine.TryGetPropertyValue(obj, propertyNames);
        private static string? TryGetName(object? o) => PlcFoundationEngine.TryGetName(o);
    }
}
