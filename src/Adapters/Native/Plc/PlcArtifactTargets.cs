using System;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;
using ExportPolicy = TiaMcp.Shared.NativeExportPolicy;

namespace TiaMcp.Adapters.Native.Plc
{
    // The state of the existing object a generated artifact would replace (BuildAndImportPlcArtifact), read with the single-file XML
    // import rules: a block or type that cannot be backed up is compared by its dates and its blocked reason.
    public sealed partial class PlcOrganisationAdapter
    {
        private TargetState[] ReadImportTarget(PlcBlockGroup group, string groupPath, string name)
        {
            var block = group.Blocks.Find(name);
            if (block == null) return Array.Empty<TargetState>();
            return ImportTargetState(groupPath, name, () => PlcImportTargetState.Read(block, groupPath, name),
                reason => PlcImportTargetState.Blocked(block, groupPath, name, reason),
                () => ExportPolicy.BlockRecoveryBlocker(_session.ReleaseKey,
                    () => PlcBlockXmlPolicy.Export(_session.ReleaseKey, block.ProgrammingLanguage.ToString()).FullProgramRestoreSupported == false,
                    () => block.IsConsistent, () => block.IsKnowHowProtected));
        }

        private static TargetState[] ReadImportTarget(PlcTypeGroup group, string groupPath, string name)
        {
            var type = group.Types.Find(name);
            if (type == null) return Array.Empty<TargetState>();
            return ImportTargetState(groupPath, name, () => PlcImportTargetState.Read(type, groupPath, name),
                reason => PlcImportTargetState.Blocked(type, groupPath, name, reason), () => ExportPolicy.ExportBlocker(type.IsConsistent));
        }

        private static TargetState[] ReadImportTarget(PlcTagTableGroup group, string groupPath, string name)
        {
            var table = group.TagTables.Find(name);
            if (table == null) return Array.Empty<TargetState>();
            return ImportTargetState(groupPath, name, () => PlcImportTargetState.Read(table, groupPath, name), null, null);
        }

        private static TargetState[] ImportTargetState(string groupPath, string name, Func<TargetState> read, Func<string, TargetState>? blocked,
            Func<string>? blocker) => ExportPolicy.ReadImportStates(new[] {
                (new ExportPolicy.RecoveryTarget { Object = groupPath + "/" + name, InspectBlocker = blocker }, read,
                    blocked ?? (reason => TargetState.Blocked("TagTable", name, groupPath, reason))) });
    }
}
