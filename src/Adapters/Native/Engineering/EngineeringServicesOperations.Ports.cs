using System;
using System.Collections.Generic;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The engineering-services, transaction and Openness reflection facade (F06, F35). Port shims: the moved bodies keep the engine
    // member names they used (ARCH-4 plan section 1.2, recipe R2). No native call here.
    public sealed partial class EngineeringServicesOperations
    {
        private readonly AdapterDomains domains;
        internal EngineeringServicesOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        // ProjectTextProbeWorker reads the release through the facade (plan section 1.3).
        public string ReleaseKey => domains.Context.ReleaseKey;
        private TiaPortal? portal => domains.Context.Portal;
        private EngineeringProject? project => domains.Context.Project;
        private IPlcBindingView lifecycle => domains.Context.Binding;
        private IPlcOrganisationSession? EngineeringPlcOrganisationSession => domains.PlcOrganisation.EngineeringPlcOrganisationSession;
        private HardwareAddressingReply RunEngineeringServicesStep(string tool, Func<Dictionary<string, object?>, string> action,
            bool requiresProject = true) => domains.Steps.RunEngineeringServicesStep(tool, action, requiresProject);
        // Owned by HardwareNetworkOperations since ARCH-4D-4.
        private IDisposable HardwareEditAccess() => domains.HardwareNetwork.HardwareEditAccess();
        // Owned by HardwareDeviceOperations since ARCH-4D-5a.
        private bool HardwareProjectMissing() => domains.HardwareDevice.HardwareProjectMissing();
        private Device? HardwareResolveDevice(string path) => domains.HardwareDevice.HardwareResolveDevice(path);
        private DeviceItem? HardwareResolveItem(string path) => domains.HardwareDevice.HardwareResolveItem(path);
        private static object? TryGetPropertyValue(object obj, params string[] propertyNames)
            => HardwareDeviceOperations.TryGetPropertyValue(obj, propertyNames);
        // Owned by HardwareDeviceOperations since ARCH-4D-5b.
        private HardwareObject ExactHardware(string[] devicePath, string[] itemPath) => domains.HardwareDevice.ExactHardware(devicePath, itemPath);
        // Session-owner member that stays in the engine (secondary projects).
        private EngineeringProject ExactOpenProject(string selector) => domains.Engine.ExactOpenProject(selector);
        // Owned by LibraryOperations since ARCH-4C-2.
        private object? LibraryValue(object? value) => domains.Libraries.LibraryValue(value);
        private static object? FindExistingByName(object collection, string name) => LibraryOperations.FindExistingByName(collection, name);
        private static TiaMcp.Adapters.Reflection.ReflectionSession LibraryReflectionValues => LibraryOperations.LibraryReflectionValues;
    }
}
