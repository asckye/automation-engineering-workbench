using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using TiaMcp.Logic.Generation;

namespace TiaMcp.Logic.Exchange
{
    public sealed class IoListBuilder
    {
        // Confirm the unit of Address.Length on V14 SP1, V17 and V21 in the real-machine check.
        private const int BitsPerHardwareLengthUnit = 1;
        private readonly List<IoListRow> _rows = new();
        private readonly List<IoAddressConflict> _conflicts = new();
        private readonly List<IoTag> _unmatched = new();
        private readonly List<IoHardwareGap> _gaps = new();
        private readonly List<IoNotRead> _notRead = new();

        private IoListBuilder() { }

        public static IoList Build(IoHardwareRange[] hardware, IoTag[] tags, string commentCulture = "")
            => new IoListBuilder().Align(hardware, tags, commentCulture);

        public static IoList BuildFromExports(IoHardwareRange[] hardware, IEnumerable<string> tableXml, string commentCulture = "")
        {
            var tables = tableXml.Select(xml => {
                var document = PlcTagTableExchange.Parse(xml);
                return (Name: PlcTagTableExchange.Name(document), Data: PlcTagTableExchange.ToTable(document));
            }).ToArray();
            return BuildFromTables(hardware, tables, commentCulture);
        }

        internal static IoList BuildFromTables(IoHardwareRange[] hardware, IReadOnlyList<(string Name, TableData Data)> tables, string commentCulture)
        {
            if (commentCulture.Length == 0)
                commentCulture = tables.SelectMany(t => t.Data.Columns).Where(PlcTagTableExchange.CommentColumn)
                    .Select(PlcTagTableExchange.Language).OrderBy(c => c, StringComparer.Ordinal).FirstOrDefault() ?? "";
            var tags = new List<IoTag>();
            foreach (var table in tables)
            {
                int Column(string name) => Array.IndexOf(table.Data.Columns, name);
                int kind = Column("Kind"), name = Column("Name"), dataType = Column("DataType"), address = Column("Address");
                int comment = Column("Comment[" + commentCulture + "]");
                tags.AddRange(table.Data.Rows.Where(r => r[kind] == "Tag").Select(r =>
                    new IoTag(table.Name, r[name], r[dataType], r[address], comment < 0 ? "" : r[comment])));
            }
            return Build(hardware, tags.ToArray(), commentCulture);
        }

        private sealed class Interval<T>
        {
            internal Interval(T item, string name, IoAddress address, long? lengthBits = null)
            {
                Item = item;
                Name = name;
                Address = address;
                EndExclusive = address.Start + (lengthBits ?? address.Width);
            }

            internal T Item { get; }
            internal string Name { get; }
            internal IoAddress Address { get; }
            internal long Start => Address.Start;
            internal long EndExclusive { get; }
        }

        private IoList Align(IoHardwareRange[] hardware, IoTag[] tags, string commentCulture)
        {
            var modules = HardwareIntervals(hardware, out int nonIoHardware);
            var signals = TagIntervals(tags, out int notIo);
            foreach (string area in new[] { "I", "Q" })
            {
                var ranges = InArea(modules, area);
                var addresses = InArea(signals, area);
                string ioType = area == "I" ? "Input" : "Output";
                AddConflicts(ranges, ioType, "hardware");
                AddConflicts(addresses, ioType, "tag");
                AlignArea(ranges, addresses);
            }
            var counts = new Dictionary<string, int>(StringComparer.Ordinal) {
                ["hardwareRanges"] = hardware.Length, ["nonIoHardwareRanges"] = nonIoHardware,
                ["tags"] = tags.Length, ["notIo"] = notIo, ["alignedTags"] = signals.Count - _unmatched.Count,
                ["rows"] = _rows.Count, ["addressConflicts"] = _conflicts.Count, ["tagsWithoutHardware"] = _unmatched.Count,
                ["hardwareWithoutTags"] = _gaps.Count, ["notRead"] = _notRead.Count
            };
            return new IoList(_rows, _conflicts, _unmatched, _gaps, _notRead, counts, commentCulture,
                tags.Select(t => t.Table).Distinct(StringComparer.Ordinal).Count());
        }

        private List<Interval<IoHardwareRange>> HardwareIntervals(IoHardwareRange[] hardware, out int nonIoHardware)
        {
            var modules = new List<Interval<IoHardwareRange>>();
            nonIoHardware = 0;
            foreach (var module in hardware)
            {
                string? area = module.IoType switch { "Input" => "I", "Output" => "Q", _ => null };
                if (area == null)
                {
                    nonIoHardware++;
                    continue;
                }
                string owner = module.OwnerPath.Length == 0 ? module.Station : string.Join("/", module.OwnerPath);
                var start = module.StartByte >= 0 ? new IoAddress(area, (long)module.StartByte * 8, 1) : null;
                foreach (string attribute in module.NotRead)
                    _notRead.Add(new IoNotRead(owner, start?.Text ?? "", attribute + " not read", IoNotRead.HardwareAttribute));
                if (start == null || module.LengthBits <= 0)
                    _notRead.Add(new IoNotRead(owner, start?.Text ?? "", "invalid hardware address range", IoNotRead.HardwareRange));
                else
                    modules.Add(new Interval<IoHardwareRange>(module, owner, start, (long)module.LengthBits * BitsPerHardwareLengthUnit));
            }

            return modules;
        }

        private List<Interval<IoTag>> TagIntervals(IoTag[] tags, out int notIo)
        {
            var signals = new List<Interval<IoTag>>();
            notIo = 0;
            foreach (var tag in tags)
            {
                if (!IoAddress.IsIo(tag.Address, exportedAddress: true))
                {
                    notIo++;
                    continue;
                }
                string name = tag.Table + "/" + tag.Name;
                if (IoAddress.TryParse(tag.Address, out var address))
                    signals.Add(new Interval<IoTag>(tag, name, address!));
                else
                    _notRead.Add(new IoNotRead(name, tag.Address, "address not recognised", IoNotRead.TagAddress));
            }

            return signals;
        }

        private static Interval<T>[] InArea<T>(IEnumerable<Interval<T>> entries, string area) =>
            entries.Where(e => e.Address.Area == area).OrderBy(e => e.Start).ThenBy(e => e.Name, StringComparer.Ordinal).ToArray();

        private void AddConflicts<T>(Interval<T>[] entries, string ioType, string kind)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                var left = entries[i];
                for (int j = i + 1; j < entries.Length && entries[j].Start < left.EndExclusive; j++)
                {
                    var right = entries[j];
                    var overlap = new IoBitRange(ioType, right.Start, Math.Min(left.EndExclusive, right.EndExclusive) - right.Start);
                    _conflicts.Add(new IoAddressConflict(kind, left.Name, right.Name, overlap));
                }
            }
        }

        private void AlignArea(Interval<IoHardwareRange>[] modules, Interval<IoTag>[] tags)
        {
            var rows = new List<(long Start, IoListRow Row)>();
            var overlaps = RecordHardwareCoverage(modules, tags, rows);
            var boundaryModules = new HashSet<Interval<IoHardwareRange>>();
            var assignedModules = new HashSet<Interval<IoHardwareRange>>();
            for (int i = 0; i < tags.Length; i++)
            {
                var tag = tags[i];
                var covered = overlaps[i];
                if (covered == null)
                {
                    _unmatched.Add(tag.Item);
                    continue;
                }
                IoHardwareRange? owner = null;
                if (covered.Any(m => tag.Start < m.Start || tag.EndExclusive > m.EndExclusive))
                {
                    boundaryModules.UnionWith(covered);
                    var parts = covered.Select(m => {
                        long start = Math.Max(tag.Start, m.Start);
                        long end = Math.Min(tag.EndExclusive, m.EndExclusive);
                        return new IoModuleOverlap(m.Name, new IoBitRange(m.Item.IoType, start, end - start));
                    }).ToArray();
                    _conflicts.Add(new IoAddressConflict(tag.Name, parts));
                }
                else if (covered.Count == 1)
                {
                    assignedModules.Add(covered[0]);
                    owner = covered[0].Item;
                }
                rows.Add((tag.Start, new IoListRow(owner, tag.Address.Text, tag.Item)));
            }
            boundaryModules.ExceptWith(assignedModules);
            foreach (var module in modules.Where(boundaryModules.Contains))
                rows.Add((module.Start, new IoListRow(module.Item, module.Address.Text, null)));
            _rows.AddRange(rows.OrderBy(r => r.Start).Select(r => r.Row));
        }

        private List<Interval<IoHardwareRange>>?[] RecordHardwareCoverage(Interval<IoHardwareRange>[] modules, Interval<IoTag>[] tags,
            List<(long Start, IoListRow Row)> rows)
        {
            var overlaps = new List<Interval<IoHardwareRange>>?[tags.Length];
            int firstTag = 0;
            foreach (var module in modules)
            {
                while (firstTag < tags.Length && tags[firstTag].EndExclusive <= module.Start) firstTag++;
                long cursor = module.Start;
                for (int i = firstTag; i < tags.Length && tags[i].Start < module.EndExclusive; i++)
                {
                    var tag = tags[i];
                    if (tag.EndExclusive <= module.Start) continue;
                    (overlaps[i] ??= new List<Interval<IoHardwareRange>>()).Add(module);

                    // Any tagged bit uses its byte. Clip the final byte to the registered bit range.
                    AddGap(module, cursor, tag.Start / 8 * 8);
                    long afterUsedByte = (tag.EndExclusive + 7) / 8 * 8;
                    cursor = Math.Max(cursor, Math.Min(module.EndExclusive, afterUsedByte));
                }
                if (cursor == module.Start)
                    rows.Add((module.Start, new IoListRow(module.Item, module.Address.Text, null)));
                AddGap(module, cursor, module.EndExclusive);
            }
            return overlaps;
        }

        private void AddGap(Interval<IoHardwareRange> module, long start, long end)
        {
            if (start < end)
                _gaps.Add(new IoHardwareGap(module.Item, new IoBitRange(module.Item.IoType, start, end - start)));
        }
    }

    public sealed class IoHardwareRange
    {
        public IoHardwareRange(string station, string[] ownerPath, int? slot, string ioType, int startByte,
            int lengthBits, string? typeName, string? orderNumber, string? typeIdentifier, string[] notRead, string[]? slotPath = null)
        {
            Station = station;
            OwnerPath = ownerPath;
            SlotPath = slotPath ?? Array.Empty<string>();
            Slot = slot;
            IoType = ioType;
            StartByte = startByte;
            LengthBits = lengthBits;
            TypeName = typeName;
            OrderNumber = orderNumber;
            TypeIdentifier = typeIdentifier;
            NotRead = notRead;
        }

        public string Station { get; }
        public string[] OwnerPath { get; }
        // The wire exposes this path on IO list rows. Hardware ranges also appear inside gap reports.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
        public string[] SlotPath { get; }
        public int? Slot { get; }
        public string IoType { get; }
        public int StartByte { get; }
        public int LengthBits { get; }
        public string? TypeName { get; }
        public string? OrderNumber { get; }
        public string? TypeIdentifier { get; }
        public string[] NotRead { get; }
    }

    public sealed class IoTag
    {
        public IoTag(string table, string name, string dataType, string address, string comment)
        {
            Table = table;
            Name = name;
            DataType = dataType;
            Address = address;
            Comment = comment;
        }

        public string Table { get; }
        public string Name { get; }
        public string DataType { get; }
        public string Address { get; }
        public string Comment { get; }
    }

    public sealed class IoListRow
    {
        internal IoListRow(IoHardwareRange? hardware, string address, IoTag? tag)
        {
            Hardware = hardware;
            Address = address;
            Signal = tag?.Name ?? "";
            DataType = tag?.DataType ?? "";
            Comment = tag?.Comment ?? "";
        }

        internal IoHardwareRange? Hardware { get; }
        public string Station => Hardware?.Station ?? "ambiguous";
        public int? Slot => Hardware?.Slot;
        public string Address { get; }
        public string Signal { get; }
        public string DataType { get; }
        public string Comment { get; }
        public string TypeName => Hardware == null ? "ambiguous" : Hardware.TypeName ?? "notRead";
        public string OrderNumber => Hardware == null ? "ambiguous" : Hardware.OrderNumber ?? "notRead";
        public string[] OwnerPath => Hardware?.OwnerPath ?? Array.Empty<string>();
        public string[] SlotPath => Hardware?.SlotPath ?? Array.Empty<string>();
    }

    public sealed class IoBitRange
    {
        public IoBitRange(string ioType, long startBit, long lengthBits)
        {
            IoType = ioType;
            StartBit = startBit;
            LengthBits = lengthBits;
        }

        public string IoType { get; }
        public long StartBit { get; }
        public long LengthBits { get; }
    }

    public sealed class IoModuleOverlap
    {
        internal IoModuleOverlap(string module, IoBitRange range) { Module = module; Range = range; }
        public string Module { get; }
        public IoBitRange Range { get; }
    }

    public sealed class IoAddressConflict
    {
        public IoAddressConflict(string kind, string left, string right, IoBitRange overlap)
        {
            Kind = kind;
            Left = left;
            Right = right;
            Overlap = overlap;
            Reason = "overlapping addresses";
            CoveredModules = Array.Empty<IoModuleOverlap>();
        }

        internal IoAddressConflict(string tag, IoModuleOverlap[] modules)
        {
            Kind = "boundary";
            Left = tag;
            Right = string.Join(", ", modules.Select(m => m.Module));
            Reason = "crosses module boundary";
            CoveredModules = modules;
            Overlap = ContiguousOverlap(modules);
        }

        private static IoBitRange? ContiguousOverlap(IoModuleOverlap[] modules)
        {
            var first = modules[0].Range;
            long end = first.StartBit + first.LengthBits;
            foreach (var part in modules)
            {
                if (part.Range.StartBit > end) return null;
                end = Math.Max(end, part.Range.StartBit + part.Range.LengthBits);
            }
            return new IoBitRange(first.IoType, first.StartBit, end - first.StartBit);
        }

        public string Kind { get; }
        public string Left { get; }
        public string Right { get; }
        public string Reason { get; }
        public IoBitRange? Overlap { get; }
        public IReadOnlyList<IoModuleOverlap> CoveredModules { get; }
    }

    public sealed class IoHardwareGap
    {
        public IoHardwareGap(IoHardwareRange hardware, IoBitRange range)
        {
            Hardware = hardware;
            Range = range;
        }

        public IoHardwareRange Hardware { get; }
        public IoBitRange Range { get; }
    }

    public sealed class IoNotRead
    {
        // Reason categories of the summary file: fixed words, never paths or native text.
        internal const string HardwareAttribute = "hardware-attribute-not-read", HardwareRange = "hardware-address-range-invalid",
            TagAddress = "tag-address-not-recognised", TableNotExported = "tag-table-not-exported", TableNotRead = "tag-table-not-read",
            Other = "other";

        public IoNotRead(string item, string address, string reason) : this(item, address, reason, Other) { }

        internal IoNotRead(string item, string address, string reason, string category)
        {
            Item = item;
            Address = address;
            Reason = reason;
            Category = category;
        }

        public string Item { get; }
        public string Address { get; }
        public string Reason { get; }
        // Not part of the reply: notRead keeps its fields.
        internal string Category { get; }
    }

    public sealed class IoList
    {
        private static readonly Lazy<JsonElement> s_languages = new Lazy<JsonElement>(ReadLanguages);

        internal IoList(IReadOnlyList<IoListRow> rows, IReadOnlyList<IoAddressConflict> conflicts, IReadOnlyList<IoTag> unmatched,
            IReadOnlyList<IoHardwareGap> gaps, IReadOnlyList<IoNotRead> notRead, IReadOnlyDictionary<string, int> counts, string commentCulture,
            int tables)
        {
            Tables = tables;
            Rows = rows;
            AddressConflicts = conflicts;
            TagsWithoutHardware = unmatched;
            HardwareWithoutTags = gaps;
            NotRead = notRead;
            Counts = counts;
            CommentCulture = commentCulture;
        }

        public IReadOnlyList<IoListRow> Rows { get; }
        public IReadOnlyList<IoAddressConflict> AddressConflicts { get; }
        public IReadOnlyList<IoTag> TagsWithoutHardware { get; }
        public IReadOnlyList<IoHardwareGap> HardwareWithoutTags { get; }
        public IReadOnlyList<IoNotRead> NotRead { get; }
        public IReadOnlyDictionary<string, int> Counts { get; }
        public string CommentCulture { get; }
        // The tag tables that contributed tags.
        internal int Tables { get; }

        // Written next to the four lists, so that a recipient of the files alone can tell a complete list from a partial one (#49).
        public const string SummaryFileName = "io-list.summary.json";

        // Without the caller's selection: the tables that contributed tags, and this list's own NotRead.
        internal byte[] WriteSummary() => WriteSummary(Tables, Tables, NotRead);

        internal static byte[] WriteSummary(int selectedTables, int readTables, IReadOnlyCollection<IoNotRead> notRead)
        {
            using var buffer = new System.IO.MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 1);
                writer.WriteBoolean("complete", notRead.Count == 0 && readTables == selectedTables);
                writer.WriteNumber("selectedTables", selectedTables);
                writer.WriteNumber("readTables", readTables);
                writer.WriteNumber("notRead", notRead.Count);
                writer.WriteStartArray("notReadReasons");
                foreach (string category in notRead.Select(n => n.Category).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal))
                    writer.WriteStringValue(category);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return buffer.ToArray();
        }

        private static JsonElement ReadLanguages()
        {
            using var stream = typeof(IoList).Assembly.GetManifestResourceStream("TiaMcp.Exchange.IoListText.json")
                ?? throw new InvalidOperationException("IO list column text is missing.");
            using var document = JsonDocument.Parse(stream);
            return document.RootElement.Clone();
        }

        public IReadOnlyDictionary<string, byte[]> WriteFiles(string fileLanguage = "zh-CN")
        {
            if (!s_languages.Value.TryGetProperty(fileLanguage, out var labels))
                throw new ArgumentException("File language must be zh-CN or en.", nameof(fileLanguage));
            string Text(string key) => labels.GetProperty(key).GetString()!;
            string[] Headers(params string[] keys) => keys.Select(Text).ToArray();
            string notRead = Text("notRead");
            string ambiguous = Text("ambiguous");
            string Slot(int? slot) => slot?.ToString(CultureInfo.InvariantCulture) ?? notRead;

            var main = new TableData(Headers("station", "slot", "address", "signal", "type", "comment", "typeName", "orderNumber"),
                Rows.Select(r => r.Hardware == null
                    ? new[] { ambiguous, ambiguous, r.Address, r.Signal, r.DataType, r.Comment, ambiguous, ambiguous }
                    : new[] { r.Station, Slot(r.Slot), r.Address, r.Signal, r.DataType, r.Comment, r.Hardware.TypeName ?? notRead,
                        r.Hardware.OrderNumber ?? notRead }));
            var conflicts = new TableData(Headers("kind", "left", "right", "reason", "firstBit", "lastBit"), AddressConflicts.SelectMany(ConflictRows));
            var unmatched = new TableData(Headers("table", "address", "signal", "type", "comment"), TagsWithoutHardware.Select(t =>
                new[] { t.Table, t.Address, t.Name, t.DataType, t.Comment }));
            var gaps = new TableData(Headers("station", "slot", "ownerPath", "firstBit", "lastBit"), HardwareWithoutTags.Select(g =>
                new[] { g.Hardware.Station, Slot(g.Hardware.Slot), string.Join("/", g.Hardware.OwnerPath), FirstBit(g.Range), LastBit(g.Range) }));
            return new Dictionary<string, byte[]>(StringComparer.Ordinal) {
                ["io-list.xlsx"] = TableFile.WriteXlsx(main, "IO"),
                ["address-conflicts.csv"] = TableFile.WriteCsv(conflicts, "address-conflicts.csv", formulaGuard: true),
                ["tags-without-hardware.csv"] = TableFile.WriteCsv(unmatched, "tags-without-hardware.csv", formulaGuard: true),
                ["hardware-without-tags.csv"] = TableFile.WriteCsv(gaps, "hardware-without-tags.csv", formulaGuard: true)
            };
        }

        private static IEnumerable<string[]> ConflictRows(IoAddressConflict conflict)
        {
            string[] Row(string right, IoBitRange range) =>
                new[] { conflict.Kind, conflict.Left, right, conflict.Reason, FirstBit(range), LastBit(range) };
            if (conflict.CoveredModules.Count == 0)
                yield return Row(conflict.Right, conflict.Overlap!);
            else
                foreach (var module in conflict.CoveredModules) yield return Row(module.Module, module.Range);
        }

        private static string FirstBit(IoBitRange range) => BitAddress(range.IoType, range.StartBit);
        private static string LastBit(IoBitRange range) => BitAddress(range.IoType, range.StartBit + range.LengthBits - 1);
        private static string BitAddress(string ioType, long bit) => new IoAddress(ioType == "Input" ? "I" : "Q", bit, 1).Text;
    }
}
