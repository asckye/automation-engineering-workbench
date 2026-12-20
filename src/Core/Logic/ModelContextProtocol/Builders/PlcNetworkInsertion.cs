using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcp.Logic.V4.Construction;

namespace TiaMcp.Logic.ModelContextProtocol
{
    // PatchPlcBlockDocument insertBlockCallNetwork: one new LAD network with one FB or FC call in an exported V21/V21.1 LAD block.
    // The FlgNet comes from FlgNetRungXmlBuilder; existing networks keep their elements, IDs and order.
    public static class PlcNetworkInsertion
    {
        public const string Action = "insertBlockCallNetwork";
        private static readonly string[] Fields = { "action", "position", "calleeName", "calleeType", "instanceDb", "inputs", "outputs",
            "title", "comment", "culture", "calleeFilePath" };

        /// <summary>
        /// Applies the changes of one PatchPlcBlockDocument call. Without an insert action this is PlcDocumentEditing.Patch and the
        /// report is null; an insert must be the only change of its call.
        /// </summary>
        public static (string Xml, JsonObject? Report) Patch(string xml, string changesJson, string expectedFingerprint)
        {
            var changes = JsonNode.Parse(changesJson) as JsonArray ?? throw new ArgumentException("changesJson must be an array.");
            int index = -1;
            for (int i = 0; i < changes.Count; i++)
                if (changes[i] is JsonObject change && change["action"] is JsonValue action && action.TryGetValue<string>(out var name) && name == Action)
                    index = i;
            if (index < 0) return (PlcDocumentEditing.Patch(xml, changesJson, expectedFingerprint), null);
            if (changes.Count != 1)
                throw Invalid(index, "action", Action + " must be the only change of its call. Patch texts or start values in a separate call with the "
                    + "new documentFingerprint.");
            return Insert(xml, (JsonObject)changes[0]!, expectedFingerprint);
        }

        private static ArgumentException Invalid(int change, string field, string message) => new ArgumentException(message,
            new ArgumentException(message, "/changes/" + change.ToString(CultureInfo.InvariantCulture) + "/" + field));

        private static ArgumentException Invalid(string field, string message) => Invalid(0, field, message);

        // Out of the supported scope: an input refusal that names the field, like any other invalid change.
        private static ArgumentException Unsupported(string field, string message) => Invalid(field, message);

        private static string? Text(JsonObject change, string field)
        {
            var node = change[field];
            if (node == null) return null;
            if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
            throw Invalid(field, field + " must be a string.");
        }

        private static string Required(JsonObject change, string field)
        {
            var text = Text(change, field);
            if (string.IsNullOrWhiteSpace(text)) throw Invalid(field, field + " is required.");
            return text!;
        }

        private static (string Xml, JsonObject Report) Insert(string xml, JsonObject change, string expectedFingerprint)
        {
            var d = PlcDocumentEditing.ValidateBlockDocument(PlcDocumentEditing.LoadDocument(xml), true);
            if (PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(d)) != expectedFingerprint)
                throw new InvalidOperationException("Document changed; inspect again before editing.");
            if (PlcDocumentEditing.LibraryBound(d)) throw new InvalidOperationException("Library-connected blocks require the library update workflow.");
            foreach (var pair in change)
                if (!Fields.Contains(pair.Key)) throw Invalid(pair.Key, "Unknown patch property " + pair.Key + " for " + Action + ".");

            // The document must come from a release of the default LAD output format's family (V21 and V21.1). The import window parser
            // reads the plain and the dotted spelling; no V21.1 export fixture exists yet.
            var format = new FlgNetFormat();
            int family = TiaMcp.Adapters.Contracts.TiaRelease.Get(format.Declaration.ReleaseKey).MajorVersion;
            string? version = TiaMcp.Adapters.Contracts.SimaticMlImportWindow.ReadVersion(d);
            if (!TiaMcp.Adapters.Contracts.SimaticMlImportWindow.TryParse(version, out var parsed)
                || !TiaMcp.Adapters.Contracts.TiaRelease.All.Any(row => row.MajorVersion == family
                    && TiaMcp.Adapters.Contracts.SimaticMlImportWindow.ApiVersion(row.Key) == parsed))
                throw Unsupported("action", Action + " supports SimaticML exported by TIA Portal V21 or V21.1 only; this document has Engineering version '"
                    + version + "'.");
            var block = PlcDocumentEditing.Block(d);
            if (PlcDocumentEditing.IsInstanceDb(block))
                throw Invalid("action", Action + " is not available for an instance DB. Insert the call into the calling OB, FB or FC.");
            if (block.Name.LocalName is not ("SW.Blocks.OB" or "SW.Blocks.FB" or "SW.Blocks.FC"))
                throw Invalid("action", Action + " needs an OB, FB or FC; this document holds " + block.Name.LocalName + ".");
            var attributes = PlcDocumentEditing.Child(block, "AttributeList");
            string language = PlcDocumentEditing.Value(attributes, "ProgrammingLanguage");
            if (language != "LAD")
                throw Unsupported("action", Action + " supports blocks whose ProgrammingLanguage is LAD; this block is " + language + ".");

            var networks = PlcDocumentEditing.Networks(d);
            int position = change["position"] is JsonValue p && p.TryGetValue<int>(out var number) ? number
                : throw Invalid("position", "position is required: the zero-based index of the new network.");
            if (position < 0 || position > networks.Length)
                throw Invalid("position", "position must be 0.." + networks.Length.ToString(CultureInfo.InvariantCulture) + " for this block.");
            string calleeName = Required(change, "calleeName");
            string calleeType = Required(change, "calleeType");
            if (calleeType is not ("FB" or "FC")) throw Invalid("calleeType", "calleeType must be FB or FC.");
            string? instanceDb = Text(change, "instanceDb");
            if (calleeType == "FB" && string.IsNullOrWhiteSpace(instanceDb))
                throw Invalid("instanceDb", "An FB call needs instanceDb: the name of an existing global instance DB of " + calleeName
                    + ". Create it first with CreatePlcInstanceDb.");
            if (calleeType == "FC" && instanceDb != null) throw Invalid("instanceDb", "An FC call has no instance DB; remove instanceDb.");

            string? title = Text(change, "title"), comment = Text(change, "comment"), culture = Text(change, "culture");
            var texts = TextCultures(d);
            string? documentCulture = null;
            if (title != null || comment != null || culture != null)
            {
                if (culture == null) throw Invalid("culture", "culture is required with title or comment.");
                documentCulture = texts.FirstOrDefault(c => string.Equals(c, culture, StringComparison.OrdinalIgnoreCase))
                    ?? throw Invalid("culture", "culture " + culture + " does not occur in this document; use a project language that the export contains.");
                if (title == null && comment == null) throw Invalid("culture", "culture needs a title or comment.");
            }

            var inputs = Pins(change, "inputs");
            var outputs = Pins(change, "outputs");
            foreach (var pin in inputs.Keys.Intersect(outputs.Keys, StringComparer.OrdinalIgnoreCase))
                throw Invalid("outputs/" + pin, "Pin " + pin + " is listed in inputs and outputs.");

            // A real export lists every callee parameter with Section and Type in interface order, so the callee export is required.
            string calleePath = Text(change, "calleeFilePath") is { Length: > 0 } path ? path
                : throw Invalid("calleeFilePath", "calleeFilePath is required: the absolute SimaticML export of " + calleeName
                    + " (ExportPlcBlock). Its interface gives every parameter of the call with its section and type.");
            var callee = CalleeInterface(calleePath, calleeName, calleeType);
            var pins = new JsonArray();
            void AddPins(Dictionary<string, JsonNode> given, string field)
            {
                foreach (var pair in given)
                {
                    var declared = callee.FirstOrDefault(c => string.Equals(c.Name, pair.Key, StringComparison.OrdinalIgnoreCase));
                    if (declared.Name == null)
                        throw Invalid(field + "/" + pair.Key, "Pin " + pair.Key + " is not an Input, Output or InOut member of " + calleeName + ".");
                    bool fits = field == "inputs" ? declared.Section is "Input" or "InOut" : declared.Section == "Output";
                    if (!fits)
                        throw Invalid(field + "/" + pair.Key, "Pin " + pair.Key + " of " + calleeName + " is " + declared.Section
                            + "; inputs take Input and InOut pins, outputs take Output pins.");
                    if (declared.Section != "Input" && pair.Value.AsObject().Single().Key is not ("global" or "local"))
                        throw Invalid(field + "/" + pair.Key, declared.Section + " pin " + pair.Key + " needs a global or local symbol operand.");
                    pins.Add(new JsonObject { ["name"] = declared.Name, ["section"] = declared.Section, ["type"] = declared.Type,
                        ["value"] = pair.Value.DeepClone() });
                }
            }
            AddPins(inputs, "inputs");
            AddPins(outputs, "outputs");

            var call = new JsonObject { ["kind"] = "call", ["block"] = calleeName, ["blockType"] = calleeType, ["pins"] = pins };
            if (instanceDb != null) call["instance"] = instanceDb;
            var rung = new JsonObject { ["series"] = new JsonArray(), ["outputs"] = new JsonArray(call) };
            XElement flgNet;
            using (var json = JsonDocument.Parse(rung.ToJsonString()))
                flgNet = FlgNetRungXmlBuilder.Build(new LadRung(json.RootElement), format, Array.Empty<string>());
            // The builder writes the wired pins. List every callee parameter in interface order; unwired ones get no wire.
            var info = flgNet.Descendants(flgNet.Name.Namespace + "CallInfo").Single();
            var wired = info.Elements(flgNet.Name.Namespace + "Parameter").ToDictionary(e => (string)e.Attribute("Name")!, StringComparer.Ordinal);
            info.Elements(flgNet.Name.Namespace + "Parameter").Remove();
            info.Add(callee.Select(c => wired.TryGetValue(c.Name, out var parameter) ? parameter : new XElement(flgNet.Name.Namespace + "Parameter",
                new XAttribute("Name", c.Name), new XAttribute("Section", c.Section), new XAttribute("Type", c.Type))));

            var before = networks.Select(PlcDocumentEditing.NetworkShape).ToArray();
            var beforeRows = new JsonArray(networks.Select((n, i) => (JsonNode)Summary(n, i)).ToArray());
            string beforeBlock = WithoutNetworks(d);
            int nextId = d.Descendants().Attributes("ID").Select(a => int.TryParse(a.Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture,
                out var id) ? id : -1).DefaultIfEmpty(-1).Max() + 1;
            string NextId() => (nextId++).ToString("X", CultureInfo.InvariantCulture);
            var unitId = NextId();
            var unit = new XElement("SW.Blocks.CompileUnit", new XAttribute("ID", unitId), new XAttribute("CompositionName", "CompileUnits"),
                new XElement("AttributeList", new XElement("NetworkSource", flgNet), new XElement("ProgrammingLanguage", "LAD")),
                new XElement("ObjectList", MultilingualText(NextId, "Comment", texts, documentCulture, comment),
                    MultilingualText(NextId, "Title", texts, documentCulture, title)));
            if (position < networks.Length) networks[position].AddBeforeSelf(unit);
            else if (networks.Length > 0) networks[networks.Length - 1].AddAfterSelf(unit);
            else
            {
                var list = block.Elements("ObjectList").SingleOrDefault() ?? throw Invalid("position", "The block has no ObjectList for networks.");
                var blockComment = list.Elements("MultilingualText").FirstOrDefault(e => (string?)e.Attribute("CompositionName") == "Comment");
                if (blockComment != null) blockComment.AddAfterSelf(unit); else list.AddFirst(unit);
            }

            // Proof by comparison: the rest of the block and every old network are unchanged, and the only new network is at position.
            var after = PlcDocumentEditing.Networks(d);
            var shapes = after.Select(PlcDocumentEditing.NetworkShape).ToArray();
            bool preserved = shapes.Length == before.Length + 1 && after[position] == unit
                && shapes.Where((_, i) => i != position).SequenceEqual(before, StringComparer.Ordinal) && WithoutNetworks(d) == beforeBlock;
            if (!preserved) throw new InvalidOperationException("The inserted document does not keep the existing networks unchanged.");
            PlcDocumentEditing.Canonical(d); // Refuses duplicate object IDs.

            var unconnected = new JsonArray(callee.Where(c => !inputs.ContainsKey(c.Name) && !outputs.ContainsKey(c.Name))
                .Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["section"] = c.Section, ["type"] = c.Type }).ToArray());
            var report = new JsonObject {
                ["action"] = Action, ["insertedIndex"] = position, ["unchangedNetworks"] = before.Length,
                ["networksBefore"] = beforeRows,
                ["networksAfter"] = new JsonArray(after.Select((n, i) => (JsonNode)Summary(n, i)).ToArray()),
                ["unconnectedPins"] = unconnected,
                ["documentFingerprint"] = PlcDocumentEditing.HashText(PlcDocumentEditing.Canonical(d)),
                ["note"] = "Parameters, sections and types come from calleeFilePath. The whole block is still replaced on import; compile is the "
                    + "authority. Not verified on a real TIA Portal."
            };
            return (d.ToString(), report);
        }

        private static string WithoutNetworks(XDocument document)
        {
            var copy = new XDocument(document);
            foreach (var network in PlcDocumentEditing.Networks(copy)) network.Remove();
            return PlcDocumentEditing.Canonical(copy);
        }

        private static Dictionary<string, JsonNode> Pins(JsonObject change, string field)
        {
            var result = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
            var node = change[field];
            if (node == null) return result;
            if (node is not JsonObject map) throw Invalid(field, field + " must be an object of pin name to operand.");
            var schema = ConstructionSchemas.For(typeof(LadOperand));
            foreach (var pair in map)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null)
                    throw Invalid(field, field + " needs a pin name and an operand for each entry.");
                if (pair.Key.Equals("en", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("eno", StringComparison.OrdinalIgnoreCase))
                    throw Invalid(field + "/" + pair.Key, "en and eno are wired by the network; remove pin " + pair.Key + ".");
                using var json = JsonDocument.Parse(pair.Value.ToJsonString());
                if (schema.Validate(json.RootElement, field) != null)
                    throw Invalid(field + "/" + pair.Key, field + "." + pair.Key + " is not an operand. Use {\"global\":[\"DB3\",\"Start\"]}, "
                        + "{\"local\":[\"Temp\"]}, {\"literal\":{\"type\":\"Bool\",\"value\":\"TRUE\"}}, {\"typed\":\"T#5s\"} or {\"constant\":\"Name\"}.");
                if (!result.ContainsKey(pair.Key)) result.Add(pair.Key, pair.Value);
                else throw Invalid(field + "/" + pair.Key, "Pin " + pair.Key + " is listed twice.");
            }
            return result;
        }

        // Input, Output and InOut members of the callee export, in declaration order.
        private static List<(string Name, string Section, string Type)> CalleeInterface(string path, string name, string type)
        {
            TiaMcp.Shared.NativeInputPolicy.RequireLocal(path, "calleeFilePath");
            XDocument callee;
            try { callee = PlcDocumentEditing.Parse(PlcDocumentEditing.Read(path)); }
            catch (Exception error) when (error is ArgumentException or System.Xml.XmlException or System.IO.IOException or InvalidOperationException)
            { throw Invalid("calleeFilePath", "calleeFilePath is not a single-block SimaticML export: " + error.Message); }
            var block = PlcDocumentEditing.Block(callee);
            if (block.Name.LocalName != "SW.Blocks." + type || PlcDocumentEditing.Name(callee) != name)
                throw Invalid("calleeFilePath", "calleeFilePath holds " + block.Name.LocalName.Replace("SW.Blocks.", "") + " " + PlcDocumentEditing.Name(callee)
                    + ", not " + type + " " + name + ".");
            var result = new List<(string Name, string Section, string Type)>();
            var face = PlcDocumentEditing.Child(block, "AttributeList").Elements().SingleOrDefault(e => e.Name.LocalName == "Interface");
            foreach (var section in face?.Descendants().Where(e => e.Name.LocalName == "Section") ?? Enumerable.Empty<XElement>())
            {
                string sectionName = (string?)section.Attribute("Name") ?? "";
                if (sectionName is not ("Input" or "Output" or "InOut")) continue;
                foreach (var member in section.Elements().Where(e => e.Name.LocalName == "Member"))
                    result.Add(((string?)member.Attribute("Name") ?? "", sectionName, (string?)member.Attribute("Datatype") ?? ""));
            }
            return result;
        }

        // Cultures of the existing network texts in document order; else those of the block texts; else all cultures of the document.
        private static List<string> TextCultures(XDocument d)
        {
            IEnumerable<string> Items(IEnumerable<XElement> owners) => owners
                .SelectMany(o => o.Elements("ObjectList").Elements("MultilingualText").Descendants().Where(e => e.Name.LocalName == "MultilingualTextItem"))
                .Select(item => PlcDocumentEditing.Value(PlcDocumentEditing.Child(item, "AttributeList"), "Culture")).Where(c => c.Length > 0);
            var list = Items(PlcDocumentEditing.Networks(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count == 0) list = Items(new[] { PlcDocumentEditing.Block(d) }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count == 0) list = PlcDocumentEditing.Cultures(d).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
            return list;
        }

        private static XElement MultilingualText(Func<string> nextId, string field, IReadOnlyList<string> cultures, string? culture, string? text)
        {
            var element = new XElement("MultilingualText", new XAttribute("ID", nextId()), new XAttribute("CompositionName", field));
            if (cultures.Count > 0)
                element.Add(new XElement("ObjectList", cultures.Select(c => new XElement("MultilingualTextItem", new XAttribute("ID", nextId()),
                    new XAttribute("CompositionName", "Items"), new XElement("AttributeList", new XElement("Culture", c),
                        new XElement("Text", c == culture ? text ?? "" : ""))))));
            return element;
        }

        // Index, title, language and readable calls such as "FB03 [DB3]".
        internal static JsonObject Summary(XElement network, int index)
        {
            var attributes = PlcDocumentEditing.Child(network, "AttributeList");
            string title = network.Elements("ObjectList").Elements("MultilingualText").Where(t => (string?)t.Attribute("CompositionName") == "Title")
                .Descendants().Where(e => e.Name.LocalName == "MultilingualTextItem")
                .Select(item => PlcDocumentEditing.Value(PlcDocumentEditing.Child(item, "AttributeList"), "Text")).FirstOrDefault(t => t.Length > 0) ?? "";
            var calls = network.Descendants().Where(e => e.Name.LocalName == "CallInfo").Select(info =>
            {
                var instance = info.Elements().FirstOrDefault(e => e.Name.LocalName == "Instance");
                string name = (string?)info.Attribute("Name") ?? "";
                return instance == null ? name : name + " [" + string.Join(".", instance.Elements().Where(e => e.Name.LocalName == "Component")
                    .Select(c => (string?)c.Attribute("Name") ?? "")) + "]";
            }).ToArray();
            var row = new JsonObject { ["index"] = index, ["title"] = title, ["language"] = PlcDocumentEditing.Value(attributes, "ProgrammingLanguage") };
            if (calls.Length > 0) row["calls"] = string.Join(", ", calls);
            return row;
        }
    }
}
