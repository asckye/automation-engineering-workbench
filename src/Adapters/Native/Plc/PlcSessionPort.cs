using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;

namespace TiaMcp.Adapters
{
    // The PLC organisation session every domain shares (formerly the engine's nested OrganisationSession).
    internal sealed partial class PlcSessionPort : IPlcOrganisationSession
    {
        private readonly PlcFoundationEngine engine;
        internal PlcSessionPort(PlcFoundationEngine engine) => this.engine = engine;
        public Siemens.Engineering.HW.HardwareObject ExactEngineeringHardware(string[] devicePath, string[] itemPath) => engine
            .ExactHardware(devicePath, itemPath);
        public string PlcSoftwarePath(PlcSoftware? software) => software == null ? "" : engine.Plcs().Single(p => object.Equals(p.Value, software)).Path;
        public (PlcSoftware Plc, string ExactPath) SelectPlc(string softwarePath)
        {
            var selected = engine.ReadSelection(softwarePath);
            return (selected.Value, selected.ExactPath);
        }
        public string ReleaseKey => engine.ReleaseKey;
        public string SerializeEvidence(Dictionary<string, object?> evidence) =>
            (engine.OrganisationEvidenceJson ?? throw new InvalidOperationException("Missing evidence formatter."))(evidence);
        public void RecordExportFailure(Exception error) => engine.OrganisationExportFailure?.Invoke(error);
        public void LogEngineeringFailure(Exception error, string message) => engine.OrganisationLogFailure?.Invoke(error, message);
        public void RecordExportPath(string? path) => engine.EngineeringRecordExportPath?.Invoke(path);
        public bool IsProjectNull() => engine.HardwareProjectMissing();
        public TiaPortal? CurrentPortal => engine.portal;
        public char[] RegexChars => new[] { '.', '*', '+', '?', '^', '$', '[', ']', '(', ')', '{', '}', '|', '\\' };
        public IEqualityComparer<object> ReferenceEqualityComparer => ReferenceComparer.Instance;
        public IDisposable AcquireHmiEditAccess() => engine.HardwareEditAccess();
        public SoftwareContainer? GetSoftwareContainer(string path) => engine.ResolveEngineeringSoftwareContainer != null
            ? engine.ResolveEngineeringSoftwareContainer(path) as SoftwareContainer : ReadContainer(path);
        public Func<object?> GetHmiImportSoftwareReader(string path)
        {
            // Resolve the container once. Admission and import read its current Software on the owning thread.
            var container = GetSoftwareContainer(path);
            return () => container?.Software;
        }
        public SoftwareContainer? ResolveSoftwareContainerUncached(string path) => ReadContainer(path);
        internal SoftwareContainer ReadContainer(string path)
        {
            var values = new List<PlcReadCandidate<SoftwareContainer>>();
            void Item(Siemens.Engineering.HW.DeviceItem item, string device, string[] groups, string prefix, int depth)
            {
                Depth(depth); string exact = Child(prefix, item.Name);
                var container = ((IEngineeringServiceProvider)item).GetService<SoftwareContainer>();
                var software = container?.Software;
                if (software != null) values
                    .Add(new PlcReadCandidate<SoftwareContainer> {
                        Value = container!, ExactPath = exact, Device = device, Host = software.Name, Groups = groups, Context = item });
                foreach (var child in item.DeviceItems) Item(child, device, groups, exact, depth + 1);
            }
            void Device(Siemens.Engineering.HW.Device device, string[] groups, string prefix)
            { foreach (var item in device.DeviceItems) Item(item, device.Name, groups, Child(prefix, device.Name), 0); }
            void Group(Siemens.Engineering.HW.DeviceUserGroup group, string[] parents, string prefix, int depth)
            {
                Depth(depth); string exact = Child(prefix, group.Name); var groups = parents.Concat(new[] { group.Name }).ToArray();
                foreach (var device in group.Devices) Device(device, groups, exact + "/devices");
                foreach (var child in group.Groups) Group(child, groups, exact + "/groups", depth + 1);
            }
            var project = engine.Project();
            foreach (var device in project.Devices) Device(device, Array.Empty<string>(), "devices");
            foreach (var group in project.DeviceGroups) Group(group, Array.Empty<string>(), "device-groups", 0);
            foreach (var device in project.UngroupedDevicesGroup.Devices) Device(device, Array.Empty<string>(), "ungrouped");
            var selected = PlcReadPathPolicy.Select(values, path);
            engine.RememberB5Container(selected.Value, selected.ExactPath + "/" + selected.Host);
            return selected.Value;
        }

        public PlcSoftware? GetPlcSoftware(string path) => engine.ReadSelection(path).Value;
        public List<(string Path, bool? Consistent)> ReadPlcConsistency(string path)
        {
            var plc = GetPlcSoftware(path)!;
            var rows = new List<(string Path, bool? Consistent)>();
            IEnumerable<(string Path, object Value)> Objects(object root, string collection, string prefix = "", int depth = 0)
            {
                if (depth > 64) throw new InvalidOperationException("Group depth exceeds 64; result is incomplete.");
                foreach (var value in PlcGroupOperations.Items(PlcGroupOperations.Get(root, collection)))
                    yield return (prefix + PlcGroupOperations.Get(value, "Name"), value);
                foreach (var sub in PlcGroupOperations.Items(PlcGroupOperations.Get(root, "Groups")))
                    foreach (var value in Objects(sub, collection, prefix + PlcGroupOperations.Get(sub, "Name") + "/", depth + 1)) yield return value;
                var system = root.GetType().GetProperty("SystemBlockGroups");
                if (system != null && collection == "Blocks") foreach (var sub in PlcGroupOperations.Items(system.GetValue(root)!))
                    foreach (var value in Objects(sub, collection, prefix + PlcGroupOperations.Get(sub, "Name") + "/", depth + 1)) yield return value;
            }
            void Scope(object? unit, string prefix)
            {
                foreach (var item in Objects(BlockRootOf(plc, unit), "Blocks")) rows.Add((prefix + item.Path, ((PlcBlock)item.Value).IsConsistent));
                foreach (var item in Objects(TypeRootOf(plc, unit), "Types")) rows.Add((prefix + "Types/" + item.Path, ((PlcType)item.Value).IsConsistent));
            }
            return TiaMcpServer.ModelContextProtocol.InvocationJournal.Native("PLC.consistency.rootAndUnits", () => {
                Scope(null, "root:/");
#if PLC_UNITS
                // API audit 2026-10-19 F1: PlcUnitProvider/Units exist from V16, SafetyUnits from V18.
                var provider = TiaMcpServer.ModelContextProtocol.InvocationJournal
                    .Native("PlcUnitProvider.GetService", () => plc.GetService<Siemens.Engineering.SW.Units.PlcUnitProvider>());
                if (provider != null) {
                    foreach (var unit in provider.UnitGroup.Units) Scope(unit, "unit:" + unit.Name + "/");
#if PLC_SAFETY_UNITS
                    foreach (var unit in provider.UnitGroup.SafetyUnits) Scope(unit, "safety:" + unit.Name + "/");
#endif
                }
#endif
                return rows;
            });
        }
        public PlcSoftware? ResolvePlc(string path, bool write) => ExactPlcForEngineering(path, write);
        public object? ResolvePlcTagTableGroup(PlcSoftware plc) => plc.TagTableGroup;
        public PlcSoftware ExactPlcForEngineering(string path, bool write)
        {
            var selected = engine.ReadSelection(path);
            if (write) engine.RequireTargetOffline(selected);
            return selected.Value;
        }
        public object ExactMasterCopyPlcSource(string path, string objectPath, bool block)
            => (block ? (object?)GetBlock(path, objectPath) : GetType(path, objectPath))
                ?? throw new PlcSoftwareException("NotFound", "Exact PLC object not found: " + objectPath);
        public void VerifyBinding(string operation) { engine.Check(); engine.RequireProjectIdentity(engine.ReadState().ProjectFile); }
        public string BindingIdentity() => engine.organisationWorkerIdentity + "\n" + System.Runtime.CompilerServices.RuntimeHelpers
            .GetHashCode(engine.project!) + "\n" + engine.ReadState().ProjectFile + "\n" + engine.ReadState().ProcessId;
        public Project? CurrentProject => engine.Project() as Project;
        public Siemens.Engineering.Library.MasterCopies.MasterCopy ExactMasterCopy(string libraryName, string path)
        {
            object library = string.IsNullOrEmpty(libraryName) ? (object)engine.Project().ProjectLibrary : engine.portal!.GlobalLibraries
                .FirstOrDefault(l => l.Name == libraryName) ?? throw new PlcSoftwareException("NotFound", "Exact global library not found: " + libraryName);
            var parts = PlcGroupOperations.Parts(path);
            object folder = PlcGroupOperations.Get(library, "MasterCopyFolder");
            foreach (var part in parts.Take(parts.Length - 1)) folder = PlcGroupOperations.Find(PlcGroupOperations.Get(folder, "Folders"), part)
                ?? throw new PlcSoftwareException("NotFound", "Master-copy folder not found: " + part);
            return (Siemens.Engineering.Library.MasterCopies.MasterCopy)(PlcGroupOperations
                    .Find(PlcGroupOperations.Get(folder, "MasterCopies"), parts.Last())
                    ?? throw new PlcSoftwareException("NotFound", "Exact master copy not found: " + path));
        }
        public object ExactObjectUnder(object root, string path, string collection, string label)
        {
            var parts = collection == "Blocks" || collection == "Types"
                ? PlcObjectPath.Parts(path, parameter: collection == "Blocks" ? "blockPath" : "typePath") : PlcGroupOperations.Parts(path);
            var group = PlcGroupOperations.Group(root, PlcObjectPath.Format(parts.Take(parts.Length - 1)),
                pathParts: value => PlcObjectPath.Parts(value, true));
            return PlcGroupOperations.Find(PlcGroupOperations.Get(group, collection), parts.Last())
                ?? throw new PlcSoftwareException("NotFound", "Exact " + label + " not found: " + path);
        }
        public object? OptionalUnit(PlcSoftware plc, string unitName, string unitKind) => PlcUnitScope.OptionalLegacy(plc, unitName, unitKind);
        public PlcBlockGroup BlockRootOf(PlcSoftware plc, object? unit) => unit == null ? plc.BlockGroup : (PlcBlockGroup)PlcGroupOperations
            .Get(unit, "BlockGroup");
        public PlcTypeGroup TypeRootOf(PlcSoftware plc, object? unit) => unit == null ? plc.TypeGroup : (PlcTypeGroup)PlcGroupOperations
            .Get(unit, "TypeGroup");
        public List<PlcBlock>? GetBlocks(string path, string regex = "")
        {
            var all = engine.Blocks(path).Select(x => x.Value);
            return (regex.Length == 0 ? all : all.Where(b => Regex.IsMatch(b.Name, regex, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))).ToList();
        }
        public void GetBlocksRecursive(PlcBlockGroup root, List<PlcBlock> result)
            => result.AddRange(BlockGroups(root).SelectMany(g => g.Value.Blocks));
        public List<string>? GetPlcTagTables(string path, out string? reason)
        { reason = null; return engine.Tables(path).Select(t => t.Path).ToList(); }
        public string AvailablePlcPathsSuffix() => " Available PLC paths: " + string.Join(", ", engine.Plcs().Select(p => p.Path));
        public bool CompilerLoggingEnabled => false;
        public void LogCompilerMessage(string path, string state, string description, int errors, int warnings, DateTime time, int nested) { }
        public void GroupCreated(string name) { }
        public HardwareAddressingReply RunHmiStepTool(string tool, Func<Dictionary<string, object?>, string> action) => engine
            .RunHardwareAddressStep(tool, action, writing: tool != "CompileDevice");
        public List<PlcCrossReference>? GetCrossReferences(string path, string objectPath, string kind, string filter, out string? reason, out bool queried)
        => new PlcCrossReferences(this).GetCrossReferences(path, objectPath, kind, filter, out reason, out queried, "", "unit");
        public string? CrossReferenceRefusal(string path) => new PlcCrossReferences(this).CrossReferenceRefusal(path);
        public List<PlcCrossReference> TryFlattenCrossReferenceResult(object result, string fallback) => PlcCrossReferences
            .TryFlattenCrossReferenceResult(result, fallback);
        public bool RecoverableAuditError(Exception error) => error.GetBaseException() is not NonRecoverableException;
        public object? DocumentMessages(object messages) => null;

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            internal static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
            public int GetHashCode(object value) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
        }
    }
}
