using System;
using System.Collections.Generic;
using Siemens.Engineering.HW;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // The classic and Unified HMI facade (F24-F28). Port shims: the moved bodies keep the engine member names they used (ARCH-4 plan
    // section 1.2, recipe R2). No native call here.
    public sealed partial class HmiOperations
    {
        private readonly AdapterDomains domains;
        internal HmiOperations(AdapterDomains domains) => this.domains = domains;

        private void Check(bool allowDisconnected = false) => domains.Context.Check(allowDisconnected);
        private string ReleaseKey => domains.Context.ReleaseKey;
        // The per-request HmiSession and UnifiedSession still take the engine (recipe R5).
        private PlcFoundationEngine Engine => domains.Engine;
        private IPlcOrganisationSession EngineeringPlcSession => domains.PlcSession;
        // Owned by EngineeringSteps since ARCH-4B-1.
        private Action<string, string>? WriteEngineeringHmiTrace => domains.Steps.WriteEngineeringHmiTrace;
        private Func<Dictionary<string, object?>?>? ReadEngineeringHmiReadFault => domains.Steps.ReadEngineeringHmiReadFault;
        private Dictionary<string, object?>? hmiReadFault => domains.Steps.hmiReadFault;
        // Owned by EngineeringServicesOperations since ARCH-4C-1.
        private Func<Exception, PlcSoftwareFailure>? EngineeringReflectionFailure => domains.EngineeringServices.EngineeringReflectionFailure;
        // Still engine members until their domain steps (ARCH-4D-5a/b Hardware).
        private DeviceItem? HardwareLegacyItem(string deviceItemPath) => domains.Engine.HardwareLegacyItem(deviceItemPath);
        private static IEnumerable<PlcFoundationEngine.NetworkNodeInfo> FindNetworkNodes(DeviceItem root, string componentSeparator = "#")
            => PlcFoundationEngine.FindNetworkNodes(root, componentSeparator);
        private static bool IsIndustrialEthernetNode(object? node) => PlcFoundationEngine.IsIndustrialEthernetNode(node);
        private static string? TryGetName(object? o) => PlcFoundationEngine.TryGetName(o);
        private static object? TryGetPropertyValue(object obj, params string[] propertyNames)
            => PlcFoundationEngine.TryGetPropertyValue(obj, propertyNames);
        private static object? TryGetEngineeringAttribute(object target, string attributeName)
            => PlcFoundationEngine.TryGetEngineeringAttribute(target, attributeName);

        // The binding fallback when no session observer is registered (ProjectSelection.BindProject, plan section 1.1): the two former
        // statements in their order, the HMI read fault first, then the content-token generation.
        internal void ResetReadFaultAndToken()
        {
            domains.Steps.hmiReadFault = null;
            _hmiTokenGeneration = Guid.NewGuid().ToString("N");
        }
    }
}
