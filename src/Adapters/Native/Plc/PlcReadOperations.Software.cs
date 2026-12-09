using System.Xml.Linq;
using System;
using TiaMcp.Adapters.Native.Plc;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcpServer.Siemens;
using TiaMcp.Adapters.Contracts;
using ExportPolicy = TiaOpenness.Shared.NativeExportPolicy;
#if PROJECT_BASE
using EngineeringProject = Siemens.Engineering.ProjectBase;
#else
using EngineeringProject = Siemens.Engineering.Project;
#endif

namespace TiaMcp.Adapters
{
    // The PLC navigation core and the root list reads, cut verbatim from PlcFoundationEngine.Software.cs (ARCH-4D-1).
    public sealed partial class PlcReadOperations
    {
        internal IEnumerable<Located<PlcSoftware>> Plcs()
        {
            var p = Project();
            foreach (var d in p.Devices) foreach (var s in DevicePlcs(d, "devices", 0)) yield return s;
            foreach (var d in p.UngroupedDevicesGroup.Devices) foreach (var s in DevicePlcs(d, "ungrouped", 0)) yield return s;
            foreach (var g in p.DeviceGroups) foreach (var s in GroupPlcs(g, "device-groups", 0)) yield return s;
        }
        private static IEnumerable<Located<PlcSoftware>> GroupPlcs(DeviceUserGroup group, string path, int depth)
        {
            Depth(depth); path = Child(path, group.Name);
            foreach (var d in group.Devices) foreach (var s in DevicePlcs(d, path + "/devices", depth + 1)) yield return s;
            foreach (var g in group.Groups) foreach (var s in GroupPlcs(g, path + "/groups", depth + 1)) yield return s;
        }
        private static IEnumerable<Located<PlcSoftware>> DevicePlcs(Device device, string path, int depth)
        {
            Depth(depth); path = Child(path, device.Name);
            foreach (var item in device.DeviceItems) foreach (var s in ItemPlcs(item, path, depth + 1)) yield return s;
        }
        private static IEnumerable<Located<PlcSoftware>> ItemPlcs(DeviceItem item, string path, int depth)
        {
            Depth(depth); path = Child(path, item.Name);
            var container = ((IEngineeringServiceProvider)item).GetService<SoftwareContainer>();
            if (container?.Software is PlcSoftware plc) yield return new Located<PlcSoftware>(path, plc);
            foreach (var child in item.DeviceItems) foreach (var s in ItemPlcs(child, path, depth + 1)) yield return s;
        }
        public PlcObjectInfo[] ListPlcs() => Plcs().Select(x => Info(x.Path, x.Value.Name, "plc-software")).ToArray();
        internal PlcSoftware Plc(string path) => ReadSelection(path).Value;

        internal static IEnumerable<Located<PlcBlockGroup>> BlockGroups(PlcBlockGroup group, string path = "", int depth = 0)
        {
            Depth(depth); yield return new Located<PlcBlockGroup>(path, group);
            foreach (var child in group.Groups) foreach (var g in BlockGroups(child, Child(path, child.Name), depth + 1)) yield return g;
        }
        internal static IEnumerable<Located<PlcTypeGroup>> TypeGroups(PlcTypeGroup group, string path = "", int depth = 0)
        {
            Depth(depth); yield return new Located<PlcTypeGroup>(path, group);
            foreach (var child in group.Groups) foreach (var g in TypeGroups(child, Child(path, child.Name), depth + 1)) yield return g;
        }
        internal static IEnumerable<Located<PlcTagTableGroup>> TagGroups(PlcTagTableGroup group, string path = "", int depth = 0)
        {
            Depth(depth); yield return new Located<PlcTagTableGroup>(path, group);
            foreach (var child in group.Groups) foreach (var g in TagGroups(child, Child(path, child.Name), depth + 1)) yield return g;
        }
        internal IEnumerable<Located<PlcBlock>> Blocks(string plc) => BlockGroups(Plc(plc).BlockGroup)
            .SelectMany(g => g.Value.Blocks.Select(b => new Located<PlcBlock>(Child(g.Path, b.Name), b)));
        private IEnumerable<Located<PlcType>> Types(string plc) => TypeGroups(Plc(plc).TypeGroup)
            .SelectMany(g => g.Value.Types.Select(t => new Located<PlcType>(Child(g.Path, t.Name), t)));
        internal IEnumerable<Located<PlcTagTable>> Tables(string plc) => TagGroups(Plc(plc).TagTableGroup)
            .SelectMany(g => g.Value.TagTables.Select(t => new Located<PlcTagTable>(Child(g.Path, t.Name), t)));
        private Located<PlcTagTable> SelectTable(string plc, string path)
        {
            return PlcExchangePolicy.SelectTable(Tables(plc),path,x=>x.Path,x=>x.Value.Name);
        }
        internal PlcTagTable Table(string plc, string path) => SelectTable(plc,path).Value;
        public PlcObjectInfo[] ListBlocks(string plc) => Blocks(plc).Select(x => Info(x.Path, x.Value.Name, x.Value.ProgrammingLanguage.ToString())).ToArray();
        public PlcObjectInfo[] ListTypes(string plc) => Types(plc).Select(x => Info(x.Path, x.Value.Name, "plc-type")).ToArray();
        public PlcObjectInfo[] ListTagTables(string plc) => Tables(plc).Select(x => Info(x.Path, x.Value.Name, "tag-table")).ToArray();
        private IEnumerable<Located<PlcTagTable>> DeclarationTables(string plc, string table, string unitName, bool includeUnits)
        {
            if (includeUnits && unitName != "") throw new ArgumentException("unitName and includeUnits cannot be combined.");
            if (includeUnits && !OpennessApi.PlcUnits.Includes(ReleaseKey))
                throw new NotSupportedException("includeUnits requires V16–V21.");
            if (unitName == "" && !includeUnits) return new[] { SelectTable(plc, table) };
            var software = Plc(plc);
            IEnumerable<Located<PlcTagTable>> Scope(object? unit, string prefix)
            {
                var tables = TagGroups(PlcUnitScope.Tags(software, unit))
                    .SelectMany(g => g.Value.TagTables.Select(t => new Located<PlcTagTable>(Child(g.Path, t.Name), t))).ToArray();
                var selected = table == "" ? tables : includeUnits ? tables.Where(t => t.Path == ObjectPathEncoding.NormalizePath(table)).ToArray() : new[] {
                    PlcExchangePolicy.SelectTable(tables, table, t => t.Path, t => t.Value.Name) };
                foreach (var selectedTable in selected) yield return new Located<PlcTagTable>(prefix + selectedTable.Path, selectedTable.Value);
            }
            if (unitName != "") return Scope(PlcUnitScope.Optional(software, unitName), "units/" + ObjectPathEncoding.EncodeSegment(unitName) + "/tag-tables/")
                .ToArray();
            return Scope(null, "root/tag-tables/")
                .Concat(PlcUnitScope.Units(software)
                        .SelectMany(unit => Scope(unit.Value, "units/" + ObjectPathEncoding.EncodeSegment(unit.Key) + "/tag-tables/")))
                .ToArray();
        }
        public PlcObjectInfo[] ListTags(string plc, string table) {
            var selected=SelectTable(plc,table); return selected.Value.Tags
                .Select(t => new PlcObjectInfo {
                    Name = t.Name, Path = Child(selected.Path, t.Name), Kind = "tag", DataType = t.DataTypeName, Value = t.LogicalAddress })
                .ToArray();
        }
        public PlcObjectInfo[] ListTagsScoped(string plc, string table, string unitName = "", bool includeUnits = false)
            => DeclarationTables(plc, table, unitName, includeUnits)
                .SelectMany(selected => selected.Value.Tags
                    .Select(t => new PlcObjectInfo {
                        Name = t.Name, Path = Child(selected.Path, t.Name), Kind = "tag", DataType = t.DataTypeName, Value = t.LogicalAddress }))
                .ToArray();
        public PlcObjectInfo[] ListUserConstants(string plc, string table) {
            var selected=SelectTable(plc,table); return selected.Value.UserConstants
                .Select(c => new PlcObjectInfo {
                    Name = c.Name, Path = Child(selected.Path, c.Name), Kind = "user-constant", DataType = c.DataTypeName, Value = c.Value })
                .ToArray();
        }
        public PlcObjectInfo[] ListUserConstantsScoped(string plc, string table, string unitName = "", bool includeUnits = false)
            => DeclarationTables(plc, table, unitName, includeUnits)
                .SelectMany(selected => selected.Value.UserConstants
                    .Select(c => new PlcObjectInfo {
                        Name = c.Name, Path = Child(selected.Path, c.Name), Kind = "user-constant", DataType = c.DataTypeName, Value = c.Value }))
                .ToArray();
        public PlcObjectInfo[] ListSystemConstants(string plc, string table) {
            var selected=SelectTable(plc,table); return selected.Value.SystemConstants
                .Select(c => new PlcObjectInfo {
                    Name = c.Name, Path = Child(selected.Path, c.Name), Kind = "system-constant", DataType = c.DataTypeName, Value = c.Value })
                .ToArray();
        }
        public PlcObjectInfo[] ListSystemConstantsScoped(string plc, string table, string unitName = "", bool includeUnits = false)
            => DeclarationTables(plc, table, unitName, includeUnits)
                .SelectMany(selected => selected.Value.SystemConstants
                    .Select(c => new PlcObjectInfo {
                        Name = c.Name, Path = Child(selected.Path, c.Name), Kind = "system-constant", DataType = c.DataTypeName, Value = c.Value }))
                .ToArray();
    }
}
