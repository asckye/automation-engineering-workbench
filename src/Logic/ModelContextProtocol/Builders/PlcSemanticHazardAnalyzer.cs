using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;
using static TiaMcpServer.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcpServer.ModelContextProtocol
{
    internal static partial class PlcSemanticHazardAnalyzer
    {
        private const string Stateful = "stateful-on-temp";
        private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex ArrayPrefix = new Regex(@"^(?:Array\s*\[[^\]]*\]\s*of\s*)+", IgnoreCase);
        private static readonly Regex StatefulType = new Regex(
            @"^(?:TON|TOF|TP|TONR|CTU|CTD|CTUD|[RF]_TRIG|IEC_\w*(?:TIMER|COUNTER))(?:_(?:L?TIME|U?[SDL]?INT))?$", IgnoreCase);
        private static readonly HashSet<string> EdgeParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "PContact", "NContact", "PCoil", "NCoil", "PBox", "NBox", "P_TRIG", "N_TRIG" };

        internal static IEnumerable<JsonObject> Analyze(BlockDocument block, XDocument? xml, HashSet<string> fbNames, JsonArray skipped)
        {
            var temp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in block.Members.Where(m => m.Section.Equals("Temp", StringComparison.OrdinalIgnoreCase)))
            {
                temp.Add(member.Path);
                string type = ArrayPrefix.Replace(member.Datatype, "").Trim();
                bool quoted = type.Length >= 2 && type[0] == '"' && type[type.Length - 1] == '"';
                string name = quoted ? type.Substring(1, type.Length - 2) : type;
                if (StatefulType.IsMatch(name) || quoted && fbNames.Contains(name))
                    yield return Finding(block, Stateful, "error", member.Path.TrimStart('#'), member.Path + " is an instance of " + member.Datatype
                        + " in Temp; Temp is not kept between calls — move it to Static or a multi-instance.");
            }

            var scl = new List<NetworkInfo>();
            if (xml == null)
                scl.AddRange(block.Networks.Where(n => n.Language.Equals("SCL", StringComparison.OrdinalIgnoreCase)));
            else if (xml.Root != null && SimaticBlock(xml.Root) is XElement owner)
            {
                var units = owner.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit");
                foreach (var pair in block.Networks.Zip(units, (network, unit) => (network, unit)))
                {
                    var source = Child(Child(pair.unit, "AttributeList"), "NetworkSource")?.Elements().FirstOrDefault();
                    if (source?.Name.LocalName == "StructuredText") scl.Add(pair.network);
                    if (source?.Name.LocalName == "FlgNet" && temp.Count != 0)
                        foreach (var finding in EdgeMemory(block, pair.network.Index, pair.unit, source, temp)) yield return finding;
                }
            }
            foreach (var finding in StateMachines(block, scl, skipped)) yield return finding;
        }

        private static IEnumerable<JsonObject> EdgeMemory(BlockDocument block, int network, XElement unit, XElement source, HashSet<string> temp)
        {
            XNamespace ns = source.Name.Namespace;
            var parts = source.Element(ns + "Parts");
            var wires = source.Element(ns + "Wires");
            if (parts == null || wires == null) yield break;

            var edges = parts.Elements(ns + "Part").Where(p => EdgeParts.Contains((string?)p.Attribute("Name") ?? ""))
                .ToLookup(p => (string?)p.Attribute("UId"));
            var operands = PlcNetworkAccess.Read(unit).Where(a => a.Scope == "LocalVariable" && a.Source.Parent == parts
                && a.Source.Element(ns + "Symbol")?.Elements(ns + "Component").FirstOrDefault()?.Attribute("Name") is XAttribute first
                && temp.Contains(MemberPathSegment(first.Value))).ToLookup(a => (string?)a.Source.Attribute("UId"));
            foreach (var wire in wires.Elements(ns + "Wire"))
            foreach (var pin in wire.Elements(ns + "NameCon").Where(p => (string?)p.Attribute("Name") == "bit"))
            foreach (var part in edges[(string?)pin.Attribute("UId")])
            foreach (var ident in wire.Elements(ns + "IdentCon"))
            foreach (var access in operands[(string?)ident.Attribute("UId")])
                yield return Finding(block, Stateful, "error", access.Operand.TrimStart('#'), (string?)part.Attribute("Name") + " uses " + access.Operand
                    + " in Temp for its bit pin; edge memory must be kept between calls.", network);
        }

        private static JsonObject Finding(BlockDocument block, string rule, string severity, string symbol, string message,
            int? network = null, int? line = null)
        {
            var result = new JsonObject { ["file"] = block.SourcePath, ["rule"] = rule, ["severity"] = severity, ["message"] = message,
                ["blockName"] = block.BlockName, ["symbol"] = symbol };
            if (network.HasValue) result["network"] = network.Value;
            if (line.HasValue) result["line"] = line.Value;
            return result;
        }
    }
}
