using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace TiaMcp.Adapters.Contracts
{
    // Pure SimaticML logic parser for the causal tracer. Deliberately has NO
    // TIA Openness dependency so it can be unit-tested standalone against exported
    // block XML. Two network shapes are handled, matched by element LocalName
    // (namespace/version agnostic):
    //   - StructuredText: token stream  (LHS := RHS;)
    //   - FlgNet (LAD/FBD): Parts (Access operands + Contact/Coil instructions) + Wires
    public static class PlcCausalTraceParser
    {
        // Test seam: run the parser on a single exported block XML file.
        public static Dictionary<string, object?> AnalyzeXmlFileForTest(string xmlPath, string tag)
        {
            var writeSites = new List<object?>();
            var readSites = new List<object?>();
            var conditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var doc = SafeXml.LoadDocument(xmlPath);
            string blockName = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value ?? Path.GetFileNameWithoutExtension(xmlPath);
            AnalyzeBlock(doc, blockName, blockName, NormalizeOperand(tag), tag, writeSites, readSites, conditions);
            return new Dictionary<string, object?>
            {
                ["block"] = blockName,
                ["tag"] = tag,
                ["writeSites"] = writeSites,
                ["readSites"] = readSites,
                ["gatingConditions"] = new List<object?>(conditions.OrderBy(x => x).Select(x => x).ToArray())
            };
        }

        public static void AnalyzeBlock(XDocument doc, string blockName, string blockPath, string normTag, string displayTag,
            List<object?> writeSites, List<object?> readSites, HashSet<string> allConditions)
        {
            var compileUnits = doc.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit").ToList();
            int netIndex = 0;
            foreach (var cu in compileUnits)
            {
                netIndex++;
                var src = cu.Descendants().FirstOrDefault(e => e.Name.LocalName == "NetworkSource");
                if (src == null) continue;
                string title = cu.Descendants().FirstOrDefault(e => e.Name.LocalName == "Title")?
                    .Descendants().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value ?? "";

                var st = src.Elements().FirstOrDefault(e => e.Name.LocalName == "StructuredText");
                var flg = src.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");

                if (st != null)
                    AnalyzeStructuredText(st, blockName, blockPath, netIndex, title, normTag, displayTag, writeSites, readSites, allConditions);
                else if (flg != null)
                    AnalyzeFlgNet(flg, blockName, blockPath, netIndex, title, normTag, displayTag, writeSites, readSites, allConditions);
            }
        }

        // ── StructuredText ───────────────────────────────────────────────────────
        private static void AnalyzeStructuredText(XElement st, string blockName, string blockPath, int netIndex, string title,
            string normTag, string displayTag, List<object?> writeSites, List<object?> readSites, HashSet<string> allConditions)
        {
            var statements = PlcNetworkAccess.Statements(st).ToList();
            var allOperandsInNet = statements.SelectMany(statement => statement)
                .Where(t => t.Name.LocalName == "Access").Select(t => PlcNetworkAccess.ResolveOperand(t, out bool lit) is string op && !lit ? op : "")
                .Where(op => op.Length > 0).ToList();
            bool netReferencesTag = allOperandsInNet.Any(o => OperandMatches(o, normTag));

            foreach (var statement in statements)
                HandleStatement(statement, blockName, blockPath, netIndex, title, normTag, allOperandsInNet, writeSites, allConditions);

            if (netReferencesTag && !TagIsWrittenInList(writeSites, blockName, netIndex))
                AddReadSite(readSites, blockName, blockPath, netIndex, title, "StructuredText");
        }

        private static void HandleStatement(List<XElement> stmt, string blockName, string blockPath,
            int netIndex, string title, string normTag, List<string> allOperandsInNet, List<object?> writeSites, HashSet<string> allConditions)
        {
            // The legacy tracer sees only direct statement tokens, including the first flat :=.
            var assignment = PlcNetworkAccess.Assignment(stmt, statementLevelOnly: false);
            if (assignment.Target == null) return;
            string lhs = PlcNetworkAccess.ResolveOperand(assignment.Target, out bool literal) ?? "";
            if (literal || !OperandMatches(lhs, normTag)) return;

            var rhs = stmt.Skip(assignment.Operator + 1).Where(t => t.Name.LocalName == "Access")
                .Select(t => (Operand: PlcNetworkAccess.ResolveOperand(t, out bool lit) ?? "", Literal: lit))
                .Where(t => !t.Literal).Select(t => t.Operand).Distinct().ToList();
            string stmtText = ReconstructStatement(stmt);

            var conds = new List<object?>();
            foreach (var c in allOperandsInNet.Distinct())
            {
                if (OperandMatches(c, normTag)) continue;
                conds.Add(c);
                allConditions.Add(c);
            }

            writeSites.Add(new Dictionary<string, object?>
            {
                ["block"] = blockName,
                ["blockPath"] = blockPath,
                ["network"] = netIndex,
                ["title"] = title,
                ["language"] = "StructuredText",
                ["writeKind"] = TraceWriteKinds["stAssign"],
                ["target"] = lhs,
                ["statement"] = stmtText,
                ["directRhsOperands"] = new List<object?>(rhs.Select(x => x).ToArray()),
                ["networkConditions"] = conds
            });
        }

        private static string ReconstructStatement(List<XElement> stmt)
        {
            var sb = new StringBuilder();
            foreach (var t in stmt)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(t.Name.LocalName == "Access" ? PlcNetworkAccess.ResolveOperand(t, out _) : (string?)t.Attribute("Text"));
            }
            sb.Append(';');
            return sb.ToString();
        }

        // ── FlgNet (LAD/FBD) ──────────────────────────────────────────────────────
        private static void AnalyzeFlgNet(XElement flg, string blockName, string blockPath, int netIndex, string title,
            string normTag, string displayTag, List<object?> writeSites, List<object?> readSites, HashSet<string> allConditions)
        {
            var parts = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts");
            if (parts == null) return;

            var accessByUid = new Dictionary<string, string>();
            var allOperands = new List<string>();
            foreach (var acc in parts.Elements().Where(e => e.Name.LocalName == "Access"))
            {
                string uid = acc.Attribute("UId")?.Value ?? "";
                bool lit;
                string op = PlcNetworkAccess.ResolveOperand(acc, out lit) ?? "";
                if (uid.Length > 0) accessByUid[uid] = op;
                if (!lit && op.Length > 0) allOperands.Add(op);
            }

            bool wroteTagHere = false;
            foreach (var coil in PlcNetworkAccess.CoilOperands(flg))
            {
                if (!accessByUid.TryGetValue(coil.OperandId, out var coilOperand) || !OperandMatches(coilOperand, normTag)) continue;
                wroteTagHere = true;
                string writeKind = TraceWriteKinds[coil.WriteKind];

                var conds = new List<object?>();
                foreach (var op in allOperands.Distinct())
                {
                    if (OperandMatches(op, normTag)) continue;
                    conds.Add(op);
                    allConditions.Add(op);
                }

                writeSites.Add(new Dictionary<string, object?>
                {
                    ["block"] = blockName,
                    ["blockPath"] = blockPath,
                    ["network"] = netIndex,
                    ["title"] = title,
                    ["language"] = "LAD",
                    ["writeKind"] = writeKind,
                    ["target"] = coilOperand,
                    ["networkConditions"] = conds
                });
            }

            if (!wroteTagHere && allOperands.Any(o => OperandMatches(o, normTag)))
                AddReadSite(readSites, blockName, blockPath, netIndex, title, "LAD");
        }

        private static readonly Dictionary<string, string> TraceWriteKinds = new Dictionary<string, string> {
            ["assign"] = "= (assign)", ["set"] = "S (set)", ["reset"] = "R (reset)", ["stAssign"] = ":="
        };

        // ── Operand resolution & matching ─────────────────────────────────────────
        public static string NormalizeOperand(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
                if (ch != '"' && ch != '#' && !char.IsWhiteSpace(ch)) sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        private static bool OperandMatches(string operand, string normTag)
        {
            string a = NormalizeOperand(operand);
            if (a.Length == 0 || normTag.Length == 0) return false;
            if (a == normTag) return true;
            string aBase = StripIndex(a);
            string tBase = StripIndex(normTag);
            if (aBase == tBase) return true;
            if (aBase.EndsWith("." + tBase, StringComparison.Ordinal)) return true;
            if (tBase.EndsWith("." + aBase, StringComparison.Ordinal)) return true;
            return false;
        }

        private static string StripIndex(string s)
        {
            int i = s.IndexOf('[');
            return i >= 0 ? s.Substring(0, i) : s;
        }

        private static void AddReadSite(List<object?> readSites, string blockName, string blockPath, int netIndex, string title, string lang)
        {
            readSites.Add(new Dictionary<string, object?>
            {
                ["block"] = blockName,
                ["blockPath"] = blockPath,
                ["network"] = netIndex,
                ["title"] = title,
                ["language"] = lang
            });
        }

        private static bool TagIsWrittenInList(List<object?> writeSites, string blockName, int netIndex)
        {
            foreach (var w in writeSites.OfType<Dictionary<string, object?>>())
                if (w["block"]?.ToString() == blockName && (w["network"] as int? ?? -1) == netIndex)
                    return true;
            return false;
        }
    }
}
