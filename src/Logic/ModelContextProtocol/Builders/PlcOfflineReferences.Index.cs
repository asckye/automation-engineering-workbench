using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Exchange;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        internal sealed class Site
        {
            internal readonly Entry Block;
            internal readonly int NetworkIndex;
            internal readonly string Name, Root, Scope, AccessKind, Title, Language;
            internal readonly string? Member, WriteKind, CoilSuffix;
            internal readonly string[] Components;

            internal Site(Entry block, int index, string title, XElement[] components, NetworkAccess access)
            {
                Block = block;
                Components = components.Select(e => (string?)e.Attribute("Name") ?? "").ToArray();
                NetworkIndex = index;
                Root = Components[0];
                Member = Components.ElementAtOrDefault(1);
                Name = string.Join(".", Components.Select(Quote));
                Title = title;
                Scope = access.Scope;
                Language = access.Language;
                AccessKind = access.Kind switch { "read" => "Read", "write" => "Write", "readWrite" => "ReadWrite", _ => "Unknown" };
                WriteKind = access.WriteKind;
                if (Scope == "GlobalVariable" && Language is "LAD" or "FBD" && WriteKind == "assign") CoilSuffix = ExactCoilSuffix(components);
            }

            internal static string Quote(string component) => "\"" + component.Replace("\"", "\"\"") + "\"";

            // Leave the root replaceable by its tag-table address. Name and Components retain the conservative reference path.
            private static string? ExactCoilSuffix(XElement[] components)
            {
                var suffix = new StringBuilder();
                for (int i = 0; i < components.Length; i++)
                {
                    var component = components[i];
                    if (i > 0) suffix.Append('.').Append(Quote((string?)component.Attribute("Name") ?? ""));
                    var ns = component.Name.Namespace;
                    if (component.Elements(ns + "Token").Any(t => (string?)t.Attribute("Text") is not ("[" or "]" or ","))) return null;
                    var indices = component.Elements(ns + "Access").Select(ConstantIndex).ToArray();
                    if (indices.Any(index => index == null) || indices.Length == 0 && (string?)component.Attribute("AccessModifier") == "Array") return null;
                    if (indices.Length > 0) suffix.Append('[').Append(string.Join(",", indices)).Append(']');
                    string slice = (string?)component.Attribute("SliceAccessModifier") ?? "undef";
                    if (slice != "undef")
                    {
                        if (slice.Length < 2 || !uint.TryParse(slice.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out uint offset))
                            return null;
                        suffix.Append(".%").Append(char.ToUpperInvariant(slice[0])).Append(offset.ToString(CultureInfo.InvariantCulture));
                    }
                }
                return suffix.ToString();
            }

            private static string? ConstantIndex(XElement access)
            {
                if ((string?)access.Attribute("Scope") is not ("LiteralConstant" or "TypedConstant")) return null;
                var ns = access.Name.Namespace;
                var constant = access.Element(ns + "Constant");
                if (constant == null) return null;
                string value = constant.Element(ns + "ConstantValue")?.Value.Trim().Replace("_", "") ?? "";
                int separator = value.IndexOf('#');
                if (separator > 0 && char.IsLetter(value[0]))
                {
                    string prefix = value.Substring(0, separator);
                    if (!prefix.Equals(constant.Element(ns + "ConstantType")?.Value, StringComparison.OrdinalIgnoreCase)
                        && prefix.ToUpperInvariant() is not ("SINT" or "INT" or "DINT" or "LINT" or "USINT" or "UINT" or "UDINT" or "ULINT"
                            or "BYTE" or "WORD" or "DWORD" or "LWORD")) return null;
                    value = value.Substring(separator + 1);
                }
                if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
                    return integer.ToString(CultureInfo.InvariantCulture);

                var parts = value.Split('#');
                if (parts.Length != 2 || parts[1].Length == 0) return null;
                int radix = parts[0] switch { "2" => 2, "8" => 8, "16" => 16, _ => 0 };
                ulong number = 0;
                foreach (char c in parts[1].ToUpperInvariant())
                {
                    int digit = "0123456789ABCDEF".IndexOf(c);
                    if (digit < 0 || digit >= radix || number > (ulong.MaxValue - (uint)digit) / (uint)radix) return null;
                    number = number * (uint)radix + (uint)digit;
                }
                return number.ToString(CultureInfo.InvariantCulture);
            }

            internal JsonObject Row(string action = "accesses")
            {
                var row = new JsonObject();
                if (action == "references") row["block"] = Block.Id;
                row["symbol"] = Name;
                row["networkIndex"] = NetworkIndex;
                if (action is "blocks" or "references") row["scope"] = Scope;
                row["accessKind"] = AccessKind;
                if (action == "references")
                    row["note"] = "Direction is classified from coils, assignments and call pin sections; Unknown means not classified.";
                if (action != "references") row["block"] = Block.Id;
                row["writeKind"] = WriteKind;
                row["blockName"] = Block.Name;
                row["network"] = NetworkIndex + 1;
                row["networkTitle"] = Title;
                row["language"] = Language;
                return row;
            }
        }

        internal sealed class ReferenceIndex
        {
            internal readonly List<Entry> Entries = new List<Entry>();
            internal readonly Dictionary<string, (string DataType, string Address)> Tags = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            internal readonly JsonArray NotRead = new JsonArray();
            internal readonly JsonArray Failures = new JsonArray();
            internal readonly JsonArray Warnings = new JsonArray();
            internal int TagTables, ClassifiedNetworks;

            internal Dictionary<string, Entry[]> ByName() =>
                Entries.GroupBy(e => e.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

            internal void Read(string path, string id, XDocument? document = null)
            {
                bool text = !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
                try
                {
                    if (text)
                        throw new NotSupportedException("Text-only SCL/S7DCL is not indexed by this structural query. Export SimaticML for explicit CallInfo " +
                            "and Symbol records.");
                    document ??= PlcDocumentEditing.LoadDocument(PlcDocumentEditing.Read(path));
                    if (document.Root?.Elements().Any(e => e.Name.LocalName == "SW.Tags.PlcTagTable") == true)
                    {
                        var table = PlcTagTableExchange.ToTable(PlcTagTableExchange.Parse(document));
                        int name = Array.IndexOf(table.Columns, "Name"), type = Array.IndexOf(table.Columns, "DataType");
                        int address = Array.IndexOf(table.Columns, "Address");
                        foreach (var row in table.Rows) Tags[row[name]] = (row[type], row[address]);
                        TagTables++;
                        return;
                    }
                    ReadBlock(PlcDocumentEditing.ValidateBlockDocument(document, editable: false), id, path);
                }
                catch (Exception ex)
                {
                    Failures.Add(new JsonObject { ["file"] = id, ["reason"] = ex.Message });
                    NotRead.Add(new JsonObject { ["file"] = id, ["reason"] = text ? "Text SCL/S7DCL is not indexed" : ex.Message });
                }
            }

            private void ReadBlock(XDocument document, string id, string path)
            {
                var block = PlcDocumentEditing.Block(document);
                var entry = new Entry { Id = id, Name = PlcDocumentEditing.Name(document), Kind = block.Name.LocalName, FilePath = path };
                var attributes = PlcDocumentEditing.Child(block, "AttributeList");
                if (entry.Kind == "SW.Blocks.OB") entry.SecondaryType = OfflineAnalysisLogic.Child(attributes, "SecondaryType")?.Value.Trim() ?? "";
                if (entry.Kind == "SW.Blocks.InstanceDB") entry.InstanceOf = OfflineAnalysisLogic.InstanceOfName(attributes);
                if (entry.Kind == "SW.Blocks.GlobalDB")
                {
                    var members = from iface in attributes.Elements() where iface.Name.LocalName == "Interface"
                                  from sections in iface.Elements() where sections.Name.LocalName == "Sections"
                                  from section in sections.Elements()
                                  where section.Name.LocalName == "Section" && (string?)section.Attribute("Name") == "Static"
                                  from member in section.Elements() where member.Name.LocalName == "Member" && member.Attribute("Name") != null
                                  select (string)member.Attribute("Name")!;
                    entry.Members.UnionWith(members);
                }
                int classified = 0;
                var unread = new List<JsonObject>();
                var networks = PlcDocumentEditing.Networks(document);
                for (int i = 0; i < networks.Length; i++)
                    if (ReadNetwork(entry, networks[i], i, unread)) classified++;
                entry.Language = PlcDocumentEditing.Value(attributes, "ProgrammingLanguage");
                if (networks.Length == 0 && entry.Language is "STL" or "GRAPH")
                    unread.Add(new JsonObject { ["file"] = id, ["reason"] = entry.Language + " block source is not classified" });
                Entries.Add(entry);
                ClassifiedNetworks += classified;
                foreach (var gap in unread) NotRead.Add(gap);
            }

            private bool ReadNetwork(Entry entry, XElement network, int index, List<JsonObject> unread)
            {
                foreach (var call in network.Descendants().Where(e => e.Name.LocalName == "CallInfo"))
                {
                    var target = OfflineAnalysisLogic.ReadCall(call);
                    if (target.Callee.Length > 0 || target.InstancePath != null)
                        entry.Calls.Add((target.Callee, index, target.InstancePath, (string?)target.Selector?.Attribute("Scope") == "GlobalVariable"));
                    else
                    {
                        Warnings.Add(entry.Id + ": unnamed CallInfo in network " + index);
                        unread.Add(Gap(entry.Id, index, "Unnamed CallInfo"));
                    }
                }
                var accesses = PlcNetworkAccess.Read(network, out var language, out bool supported);
                var title = network.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultilingualText"
                    && (string?)e.Attribute("CompositionName") == "Title");
                string networkTitle = title == null ? "" : OfflineAnalysisLogic.MultilingualTextValue(title);
                bool unknown = false;
                bool absoluteAddress = false, missingSymbol = false;
                foreach (var access in accesses)
                {
                    unknown |= access.Kind == "unknown";
                    if (access.Scope is not ("GlobalVariable" or "GlobalConstant" or "Address")) continue;
                    var symbol = access.Source.Elements().SingleOrDefault(e => e.Name.LocalName == "Symbol");
                    var components = symbol?.Elements().Where(e => e.Name.LocalName == "Component").ToArray();
                    if (components?.Length > 0) entry.Symbols.Add(new Site(entry, index, networkTitle, components, access));
                    else if (access.Source.Elements().Any(e => e.Name.LocalName == "Address")) absoluteAddress = true;
                    else missingSymbol = true;
                }
                if (absoluteAddress) unread.Add(Gap(entry.Id, index, "Absolute address has no symbol"));
                if (missingSymbol) unread.Add(Gap(entry.Id, index, "Global access has no symbol components"));
                if (!supported) unread.Add(Gap(entry.Id, index, language + " network source is missing or not classified"));
                else if (unknown) unread.Add(Gap(entry.Id, index, "One or more operand accesses could not be classified"));
                return supported;
            }

            private static JsonObject Gap(string id, int index, string reason) =>
                new JsonObject { ["file"] = id, ["network"] = index + 1, ["reason"] = reason };

            internal JsonObject Coverage() => new JsonObject {
                ["indexedBlocks"] = Entries.Count, ["tagTables"] = TagTables, ["globalDbs"] = Entries.Count(e => e.Kind == "SW.Blocks.GlobalDB"),
                ["classifiedNetworks"] = ClassifiedNetworks, ["notRead"] = NotRead,
                ["notCovered"] = new JsonArray("indirect/dynamic calls", "HMI", "external clients", "text SCL", "STL", "GRAPH", "unexported objects")
            };
        }
    }
}
