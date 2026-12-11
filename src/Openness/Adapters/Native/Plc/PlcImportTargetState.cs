using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters.Native.Plc
{
    internal static class PlcImportTargetState
    {
        internal static TargetState Read(PlcBlock block, string group, string? name = null)
        {
            var (fingerprint, status) = Fingerprint(block);
            return new TargetState(block.GetType().Name, name ?? block.Name, group, block.ModifiedDate, block.InterfaceModifiedDate, block.CodeModifiedDate,
                fingerprint, status);
        }

        internal static TargetState Read(PlcType type, string group, string? name = null)
        {
            var (fingerprint, status) = Fingerprint(type);
            return new TargetState("UDT", name ?? type.Name, group, type.ModifiedDate, type.InterfaceModifiedDate,
                fingerprint: fingerprint, fingerprintStatus: status);
        }

        // A target that cannot be backed up: dates only, without the fingerprint provider.
        internal static TargetState Blocked(PlcBlock block, string group, string name, string reason) =>
            TargetState.Blocked(block.GetType().Name, name, group, reason, block.ModifiedDate, block.InterfaceModifiedDate, block.CodeModifiedDate);

        internal static TargetState Blocked(PlcType type, string group, string name, string reason) =>
            TargetState.Blocked("UDT", name, group, reason, type.ModifiedDate, type.InterfaceModifiedDate);

        internal static TargetState Read(PlcTagTable table, string group, string? name = null) =>
            TargetState.TagTable(name ?? table.Name, group, table.ModifiedTimeStamp);

        private static (string? Value, string Status) Fingerprint(IEngineeringServiceProvider target)
        {
#if PLC_INTEGRITY_PROVIDERS
            var provider = target.GetService<FingerprintProvider>();
            if (provider == null) return (null, "unavailable");
            IList<Fingerprint> records;
            try
            {
                records = provider.GetFingerprints();
            }
            catch (EngineeringTargetInvocationException) /* swallow(native-fallback): inconsistent objects have dates but no usable fingerprint. */
            {
                return (null, "unavailable-inconsistent");
            }
            if (records == null || records.Count == 0) return (null, "unavailable");
            return (TargetStatePolicy.Fingerprint(records.Select(f => new KeyValuePair<string, string>(f.Id.ToString(), f.Value))), "available");
#else
            return (null, "unsupported-release");
#endif
        }
    }
}
