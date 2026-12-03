using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcpServer.ModelContextProtocol;

namespace TiaMcp.Logic.Exchange
{
    public static class DataBlockLayoutExchange
    {
        private static readonly string[] Columns = { "SymbolPath", "S7Address", "ByteOffset", "BitOffset", "SizeBits", "DataType", "StartValue", "Comment" };
        private static readonly Regex Identifier = new Regex(@"\A[A-Za-z_][A-Za-z_0-9]*\z", RegexOptions.CultureInvariant);
        private const RegexOptions TypeOptions = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        private static readonly Regex StringType = new Regex(@"\A(W?String)(?:\s*\[\s*(\d+)\s*\])?\z", TypeOptions);
        private static readonly Regex ArrayType = new Regex(@"\AArray\s*\[([^\]]+)\]\s+of\s+(.+)\z", TypeOptions);
        private static readonly Regex Range = new Regex(@"\A\s*([+-]?[0-9]+)\s*\.\.\s*([+-]?[0-9]+)\s*\z", RegexOptions.CultureInvariant);
        private const string RowLimit = "layout has more than 10000 rows; export the DB in parts";

        public static XDocument Parse(string xml) => PlcDocumentEditing.LoadDocument(xml, LoadOptions.PreserveWhitespace);

        public static TableData ToTable(XDocument document, Func<IEnumerable<XDocument>> udtExports, JsonObject data)
        {
            var objects = document.Root?.Elements().Where(e => e.Name.LocalName is not ("Engineering" or "DocumentInfo")).ToArray();
            if (document.Root?.Name.LocalName != "Document" || objects?.Length != 1 || objects[0].Name.LocalName != "SW.Blocks.GlobalDB")
                throw new ArgumentException("dataBlockLayout requires exactly one global DB.");
            var attributes = PlcDocumentEditing.Child(objects[0], "AttributeList");
            if (PlcDocumentEditing.Value(attributes, "MemoryLayout") != "Standard")
                throw new ArgumentException("only standard-access DBs have absolute addresses");
            string name = PlcDocumentEditing.Value(attributes, "Name");
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Block Name is missing.");
            if (!int.TryParse(PlcDocumentEditing.Value(attributes, "Number"), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                throw new ArgumentException("A numeric DB Number is required.");
            string culture = attributes.Descendants().Where(e => e.Name.LocalName == "MultiLanguageText" && e.Parent?.Name.LocalName == "Comment")
                .Select(e => (string?)e.Attribute("Lang")).Where(c => !string.IsNullOrEmpty(c)).OrderBy(c => c, StringComparer.Ordinal).FirstOrDefault() ?? "";
            var builder = new Builder(number, culture, udtExports, data);
            return builder.Build(name, InterfaceSection(attributes, "Static"));
        }

        private static XElement InterfaceSection(XElement attributes, string name)
        {
            var sections = PlcDocumentEditing.Child(PlcDocumentEditing.Child(attributes, "Interface"), "Sections");
            return sections.Elements().Single(e => e.Name.LocalName == "Section" && (string?)e.Attribute("Name") == name);
        }

        private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";
        private static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);

        // Elementary widths in a standard S7 DB, in bits. DTL occupies twelve bytes.
        private static int ScalarBits(string type) => type.ToUpperInvariant() switch {
            "BOOL" => 1,
            "BYTE" or "CHAR" or "SINT" or "USINT" => 8,
            "INT" or "UINT" or "WORD" or "DATE" or "S5TIME" or "WCHAR" => 16,
            "DINT" or "UDINT" or "DWORD" or "REAL" or "TIME" or "TIME_OF_DAY" => 32,
            "LINT" or "ULINT" or "LWORD" or "LREAL" or "LTIME" or "LTIME_OF_DAY" or "LDT" or "DATE_AND_TIME" => 64,
            "DTL" => 96, _ => 0
        };

        // Bools pack continuously. Byte-sized scalars advance to the next byte, and all other types start on an even byte.
        private static long StartBit(long cursor, int scalarBits) => scalarBits switch {
            1 => cursor, 8 => (cursor + 7) / 8 * 8, _ => EvenByte(cursor)
        };

        // Structs, UDTs, arrays and the DB end at an even byte boundary.
        private static long EvenByte(long bits) => (bits + 15) / 16 * 16;

        // String uses a two-byte header and one byte per character. WString uses four and two respectively.
        private static long StringBytes(string type, out bool oddString)
        {
            oddString = false;
            var match = StringType.Match(type);
            if (!match.Success) return 0;
            bool wide = match.Groups[1].Value.StartsWith("W", StringComparison.OrdinalIgnoreCase);
            int capacity = 254;
            if (match.Groups[2].Success && !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out capacity)) return 0;
            oddString = !wide && capacity % 2 != 0;
            return wide ? 2L * capacity + 4 : capacity + 2L;
        }

        private static IEnumerable<XElement> Children(XElement parent) => parent.Elements().Where(e => e.Name.LocalName == "Member")
            .Concat(parent.Elements().Where(e => e.Name.LocalName == "Sections").SelectMany(e => e.Elements().Where(s => s.Name.LocalName == "Section"))
                .SelectMany(s => s.Elements().Where(e => e.Name.LocalName == "Member")));

        private sealed class Field(string path, string type, XElement shape, XElement? values, XElement? defaults)
        {
            internal string Path { get; } = path;
            internal string Type { get; } = type;
            internal XElement Shape { get; } = shape;
            internal XElement? Values { get; } = values;
            internal XElement? Defaults { get; } = defaults;
        }

        private sealed class Builder(int dbNumber, string culture, Func<IEnumerable<XDocument>> udtExports, JsonObject data)
        {
            private readonly TableData table = new TableData(Columns, Array.Empty<string[]>());
            private readonly Stack<(IEnumerator<Field> Fields, Action? Finish)> frames = new();
            private readonly HashSet<string> active = new(StringComparer.Ordinal);
            private readonly SortedSet<string> used = new(StringComparer.Ordinal);
            private readonly HashSet<string> missing = new(StringComparer.Ordinal);
            private readonly JsonArray notRead = new();
            private Dictionary<string, XElement>? types;
            private long cursor;

            internal TableData Build(string name, XElement section)
            {
                data["notRead"] = notRead;
                data["commentCulture"] = culture;
                frames.Push((Fields(section, Quote(name), null).GetEnumerator(), null));
                // Each frame completes its container after the last child, independently of the CLR call stack.
                while (frames.Count != 0)
                {
                    var (fields, finish) = frames.Peek();
                    if (fields.MoveNext()) Place(fields.Current);
                    else { frames.Pop(); fields.Dispose(); finish?.Invoke(); }
                }
                if (notRead.Count != 0) throw new ArgumentException("Required UDT exports could not be resolved.");
                data["layout"] = new JsonObject {
                    ["dbName"] = name, ["dbNumber"] = dbNumber, ["memoryLayout"] = "Standard", ["sizeBytes"] = checked((int)(EvenByte(cursor) / 8)),
                    ["udtsUsed"] = new JsonArray(used.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()) };
                return table;
            }

            private ArgumentException Unsupported(Field field, string reason)
            {
                data["unsupportedType"] = new JsonObject { ["member"] = field.Path, ["dataType"] = field.Type, ["reason"] = reason };
                return new ArgumentException(field.Path + " (" + field.Type + "): " + reason);
            }

            private IEnumerable<Field> Fields(XElement parent, string path, XElement? overrides)
            {
                var byName = overrides == null ? null : Children(overrides).ToDictionary(e => (string)e.Attribute("Name")!, StringComparer.Ordinal);
                Field? precedingOddString = null;
                foreach (var member in Children(parent))
                {
                    string name = (string?)member.Attribute("Name") ?? "";
                    if (name.Length == 0) throw new ArgumentException("A member Name is missing in " + path + ".");
                    string type = ((string?)member.Attribute("Datatype") ?? "").Trim();
                    if (precedingOddString != null && ScalarBits(type) is 1 or 8)
                        throw Unsupported(precedingOddString, "Padding before the following Bool or byte-sized member is unconfirmed.");
                    XElement? values = null;
                    byName?.TryGetValue(name, out values);
                    var field = new Field(path + "." + (Identifier.IsMatch(name) ? name : Quote(name)), type, member, values, member);
                    StringBytes(type, out bool oddString);
                    precedingOddString = oddString ? field : null;
                    yield return field;
                }
            }

            private string? Comment(XElement? element) => element?.Elements().Where(e => e.Name.LocalName == "Comment").SelectMany(c => c.Elements())
                .FirstOrDefault(e => e.Name.LocalName == "MultiLanguageText" && (string?)e.Attribute("Lang") == culture)?.Value;

            private static string? StartValue(XElement? element) => element?.Elements().SingleOrDefault(e => e.Name.LocalName == "StartValue")?.Value;

            private void Place(Field field)
            {
                if (table.Rows.Count == TableFile.MaximumRows) throw new ArgumentException(RowLimit);
                int scalar = ScalarBits(field.Type);
                long start = StartBit(cursor, scalar);
                cursor = start;
                var row = new[] { field.Path, "", Number(start / 8), scalar == 1 ? Number(start % 8) : "", "", field.Type,
                    StartValue(field.Values) ?? StartValue(field.Defaults) ?? "", Comment(field.Values) ?? Comment(field.Defaults) ?? "" };
                table.Rows.Add(row);
                long bits = scalar != 0 ? scalar : 8 * StringBytes(field.Type, out _);
                if (bits != 0)
                {
                    cursor += bits;
                    SetSizeAndAddress(row, start, bits);
                    return;
                }

                IEnumerable<Field> children;
                string? udt = null;
                var array = ArrayType.Match(field.Type);
                if (array.Success) children = Elements(field, array);
                else if (field.Type.Equals("Struct", StringComparison.OrdinalIgnoreCase)) children = Fields(field.Shape, field.Path, field.Values);
                else if (field.Type.Length > 2 && field.Type[0] == '"' && field.Type[field.Type.Length - 1] == '"')
                {
                    udt = field.Type.Substring(1, field.Type.Length - 2).Replace("\"\"", "\"");
                    var definition = Resolve(udt);
                    if (definition == null) return; // Collect other missing declarations before refusing the whole table.
                    if (definition.Name.LocalName != "SW.Types.PlcStruct") throw Unsupported(field, "FB instance layout is unsupported.");
                    if (!active.Add(udt)) throw Unsupported(field, "UDT cycle at " + udt + ".");
                    used.Add(udt);
                    children = Fields(InterfaceSection(PlcDocumentEditing.Child(definition, "AttributeList"), "None"), field.Path, field.Values ?? field.Shape);
                }
                else throw Unsupported(field, "No confirmed standard-access layout for this type.");
                frames.Push((children.GetEnumerator(), () => {
                    if (udt != null) active.Remove(udt);
                    cursor = EvenByte(cursor);
                    SetSizeAndAddress(row, start, cursor - start);
                }));
            }

            private void SetSizeAndAddress(string[] row, long start, long bits)
            {
                string prefix = "DB" + Number(dbNumber) + ".DB", offset = Number(start / 8);
                row[4] = Number(bits);
                row[1] = bits switch {
                    1 => prefix + "X" + offset + "." + Number(start % 8), 8 => prefix + "B" + offset,
                    16 => prefix + "W" + offset, 32 => prefix + "D" + offset,
                    _ => "P#" + prefix + "X" + offset + ".0 BYTE " + Number(bits / 8)
                };
            }

            private XElement? Resolve(string name)
            {
                if (types == null)
                {
                    types = new Dictionary<string, XElement>(StringComparer.Ordinal);
                    foreach (var document in udtExports())
                    foreach (var type in document.Root?.Elements().Where(e => e.Name.LocalName is "SW.Types.PlcStruct" or "SW.Blocks.FB")
                        ?? Enumerable.Empty<XElement>())
                    {
                        string declared = PlcDocumentEditing.Value(PlcDocumentEditing.Child(type, "AttributeList"), "Name");
                        if (types.ContainsKey(declared)) throw new ArgumentException("Duplicate type export for " + declared + ".");
                        types.Add(declared, type);
                    }
                }
                if (types.TryGetValue(name, out var result)) return result;
                if (missing.Add(name)) notRead.Add(new JsonObject { ["name"] = name, ["reason"] = "UDT export missing" });
                return null;
            }

            // Expand in row-major order. Bool elements consume one bit each, and other elements use their own natural alignment.
            private IEnumerable<Field> Elements(Field field, Match array)
            {
                string type = array.Groups[2].Value.Trim();
                var dimensions = array.Groups[1].Value.Split(',');
                StringBytes(type, out bool oddString);
                if (oddString) throw Unsupported(field, "Array element padding for odd String lengths is unconfirmed.");
                if (dimensions.Length > 1 && ScalarBits(type) == 1) throw Unsupported(field, "Multi-dimensional Bool array packing is unconfirmed.");
                var lower = new int[dimensions.Length];
                var lengths = new int[dimensions.Length];
                int count = 1;
                for (int d = 0; d < dimensions.Length; d++)
                {
                    var range = Range.Match(dimensions[d]);
                    bool Literal(string text, out int n) => int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);
                    if (!range.Success || !Literal(range.Groups[1].Value, out lower[d]) || !Literal(range.Groups[2].Value, out int last) || last < lower[d])
                        throw Unsupported(field, "Array bounds must be ordered integer literals.");
                    long length = (long)last - lower[d] + 1;
                    if (length * count > TableFile.MaximumRows - table.Rows.Count) throw new ArgumentException(RowLimit);
                    lengths[d] = (int)length;
                    count *= lengths[d];
                }
                static Dictionary<string, XElement>? Values(XElement? member) => member?.Elements().Where(e => e.Name.LocalName == "Subelement")
                    .ToDictionary(e => ((string?)e.Attribute("Path") ?? "").Trim('[', ']').Replace(" ", ""), StringComparer.Ordinal);
                var values = Values(field.Values);
                var defaults = Values(field.Shape);
                var indices = new string[dimensions.Length];
                for (int i = 0; i < count; i++)
                {
                    int ordinal = i;
                    for (int d = dimensions.Length - 1; d >= 0; d--)
                    {
                        indices[d] = Number(lower[d] + ordinal % lengths[d]);
                        ordinal /= lengths[d];
                    }
                    string index = string.Join(",", indices);
                    XElement? actual = null, fallback = null;
                    values?.TryGetValue(index, out actual);
                    defaults?.TryGetValue(index, out fallback);
                    yield return new Field(field.Path + "[" + index + "]", type, field.Shape, actual ?? fallback, fallback);
                }
            }
        }
    }
}
