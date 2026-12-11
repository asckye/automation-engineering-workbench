using System.Xml.Linq;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaMcp.Adapters.Contracts;

namespace Siemens.Engineering.HW.Features
{
    public sealed class SoftwareContainer { public SW.PlcSoftware? Software { get; set; } }
}

namespace Siemens.Engineering.SW
{
    public class PlcSoftware
    {
        public Units.PlcUnitProvider UnitProvider { get; } = new();
        public PlcBlockGroup BlockGroup { get; } = new();
        public PlcTypeGroup TypeGroup { get; } = new();
        public PlcTagTableGroup TagTableGroup { get; } = new();
    }
}

namespace Siemens.Engineering.SW.Tags
{
    public sealed class PlcTagTable
    {
        public Action<string>? OnRead { get; set; }
        public string Name { get => Read(nameof(Name), field); set; } = "";
        public bool IsDefault { get => Read(nameof(IsDefault), field); set; }
        public List<object> UserConstants { get => Read(nameof(UserConstants), field); } = new();
        public Action? OnDelete { get; set; }
        public void Delete() => OnDelete!();
        public NamedList<CrossReference.ServiceProvider> Tags { get => Read(nameof(Tags), field); } = new();
        public NamedList<CrossReference.ServiceProvider> SystemConstants { get => Read(nameof(SystemConstants), field); } = new();

        private T Read<T>(string property, T value)
        {
            OnRead?.Invoke(property);
            return value;
        }
    }
    public class PlcTagTableGroup
    {
        public string Name { get; set; } = "";
        public NamedList<PlcTagTableGroup> Groups { get; } = new();
        public PlcTagTableComposition TagTables { get; } = new();
    }
    public sealed class PlcTagTableComposition : NamedList<PlcTagTable>
    {
        public Action<PlcTagTable>? OnImport;
        public Func<string, PlcTagTable?>? OnFind;
        public new PlcTagTable? Find(string name) => OnFind == null ? base.Find(name) : OnFind(name);
        public List<PlcTagTable> Import(FileInfo file, ImportOptions mode)
        {
            var table = new PlcTagTable { Name = SimaticMlImportWindow.ReadObject(XDocument.Load(file.FullName))!.Value.Name };
            OnImport?.Invoke(table);
            Add(table);
            return [table];
        }
    }
}

namespace Siemens.Engineering.SW.Types
{
    public sealed class PlcTypeComposition : NamedList<PlcType>
    {
        public List<PlcType> Import(FileInfo file, ImportOptions mode)
        {
            var type = new PlcType { Name = SimaticMlImportWindow.ReadObject(XDocument.Load(file.FullName))!.Value.Name };
            Add(type);
            return [type];
        }
    }
}

namespace TiaMcp.Adapters.Native.Plc
{
    // Stand-in for PlcArtifactTargets.cs: an existing object is reported by identity only (no dates or blockers in this fixture).
    public sealed partial class PlcOrganisationAdapter
    {
        private static TargetState[] Existing(bool found, string kind, string groupPath, string name) =>
            found ? new[] { new TargetState(kind, name, groupPath, null, fingerprintStatus: "fixture") } : Array.Empty<TargetState>();
        private TargetState[] ReadImportTarget(PlcBlockGroup group, string groupPath, string name) =>
            Existing(group.Blocks.Find(name) != null, "FC", groupPath, name);
        private static TargetState[] ReadImportTarget(PlcTypeGroup group, string groupPath, string name) =>
            Existing(group.Types.Find(name) != null, "UDT", groupPath, name);
        private static TargetState[] ReadImportTarget(PlcTagTableGroup group, string groupPath, string name) =>
            Existing(group.TagTables.Find(name) != null, "TagTable", groupPath, name);
    }
}
