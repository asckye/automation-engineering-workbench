using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Exchange;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        private sealed class Site
        {
            internal readonly Entry Block;
            internal readonly int NetworkIndex;
            internal readonly string Name, Root, Scope, AccessKind, Title, Language;
            internal readonly string? Member, WriteKind;

            internal Site(Entry block, int index, string title, string[] components, NetworkAccess access)
            {
                Block = block;
                NetworkIndex = index;
                Root = components[0];
                Member = components.ElementAtOrDefault(1);
                Name = string.Join(".", components.Select(c => "\"" + c.Replace("\"", "\"\"") + "\""));
                Title = title;
                Scope = access.Scope;
                Language = access.Language;
                AccessKind = access.Kind switch { "read" => "Read", "write" => "Write", "readWrite" => "ReadWrite", _ => "Unknown" };
                WriteKind = access.WriteKind;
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

        private sealed class ReferenceIndex
        {
            internal readonly List<Entry> Entries = new List<Entry>();
            internal readonly Dictionary<string, (string DataType, string Address)> Tags = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            internal readonly JsonArray NotRead = new JsonArray();
            internal readonly JsonArray Failures = new JsonArray();
            internal readonly JsonArray Warnings = new JsonArray();
            internal int TagTables, ClassifiedNetworks;

            internal void Read(string path, string id)
            {
                bool text = !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
                try
                {
                    if (text)
                        throw new NotSupportedException("Text-only SCL/S7DCL is not indexed by this structural query. Export SimaticML for explicit CallInfo " +
                            "and Symbol records.");
                    var document = PlcDocumentEditing.LoadDocument(PlcDocumentEditing.Read(path));
                    if (document.Root?.Elements().Any(e => e.Name.LocalName == "SW.Tags.PlcTagTable") == true)
                    {
                        var table = PlcTagTableExchange.ToTable(PlcTagTableExchange.Parse(document));
                        int name = Array.IndexOf(table.Columns, "Name"), type = Array.IndexOf(table.Columns, "DataType");
                        int address = Array.IndexOf(table.Columns, "Address");
                        foreach (var row in table.Rows) Tags[row[name]] = (row[type], row[address]);
                        TagTables++;
                        return;
                    }
                    ReadBlock(PlcDocumentEditing.ValidateBlockDocument(document, editable: false), id);
                }
                catch (Exception ex)
                {
                    Failures.Add(new JsonObject { ["file"] = id, ["reason"] = ex.Message });
                    NotRead.Add(new JsonObject { ["file"] = id, ["reason"] = text ? "Text SCL/S7DCL is not indexed" : ex.Message });
                }
            }

            private void ReadBlock(XDocument document, string id)
            {
                var block = PlcDocumentEditing.Block(document);
                var entry = new Entry { Id = id, Name = PlcDocumentEditing.Name(document), Kind = block.Name.LocalName };
                var attributes = PlcDocumentEditing.Child(block, "AttributeList");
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
                string blockLanguage = PlcDocumentEditing.Value(attributes, "ProgrammingLanguage");
                if (networks.Length == 0 && blockLanguage is "STL" or "GRAPH")
                    unread.Add(new JsonObject { ["file"] = id, ["reason"] = blockLanguage + " block source is not classified" });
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
                    var components = symbol?.Elements().Where(e => e.Name.LocalName == "Component")
                        .Select(e => (string?)e.Attribute("Name") ?? "").ToArray();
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
