using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcp.Adapters.Contracts;

namespace TiaMcpServer.ModelContextProtocol
{
    internal static partial class StlSourceAnalyzer
    {
        private const int StructureLimit = 2000;
        private static readonly Dictionary<string, string> German = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["U"] = "A", ["UN"] = "AN", ["SPA"] = "JU", ["SPB"] = "JC", ["SPBN"] = "JCN", ["SPBB"] = "JCB", ["SPBNB"] = "JNB",
            ["SPBI"] = "JBI", ["SPBIN"] = "JNBI", ["SPO"] = "JO", ["SPS"] = "JOS", ["SPZ"] = "JZ", ["SPN"] = "JN", ["SPP"] = "JP",
            ["SPM"] = "JM", ["SPPZ"] = "JPZ", ["SPMZ"] = "JMZ", ["SPU"] = "JUO", ["SPL"] = "JL", ["AUF"] = "OPN", ["TDB"] = "CDB"
        };
        private static readonly HashSet<string> International = new HashSet<string>(German.Values);
        private static readonly HashSet<string> Jumps = new HashSet<string>("JU JC JCN JCB JNB JBI JNBI JO JOS JZ JN JP JM JPZ JMZ JUO JL LOOP".Split(' '));
        private static readonly Regex LabelOperand = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");
        private static readonly Regex AbsoluteAddress = new Regex(@"^(?:[IQML]\d+\.[0-7](?::P)?|(?:[IQML]|PI|PQ)[BWD]\d+(?::P)?|" +
            @"(?:DB\d+\.)?DB(?:X\d+\.[0-7]|[BWD]\d+)|[TC]\d+)$");
        private static readonly Regex GermanArea = new Regex(@"^(PE|PA|E|A|Z)(?=[BWD]?\d)");
        private static readonly Regex Brackets = new Regex(@"\[[^\[\]]*\]");
        private static readonly Regex Register = new Regex(@"\bAR[12]\b", Syntax);
        private static readonly Regex Quoted = new Regex(@"""(?:[^""]|"""")*""|'(?:[^']|'')*'");
        private static readonly (string Id, string Category, string Severity, string Message)[] Rules =
        {
            ("STL001", "addressRegister", "warning", "Address-register access. Use arrays or structured references in SCL."),
            ("STL002", "memoryIndirect", "warning", "Memory-indirect addressing. Resolve the indexed target in SCL."),
            ("STL003", "dbRegister", "warning", "DB register access. Identify the active data block before rewriting in SCL."),
            ("STL004", "pointerLiteral", "warning", "Pointer literal. Check the target and length in the SCL interface."),
            ("STL005", "accumulator", "warning", "Accumulator operation. Preserve intermediate values explicitly in SCL."),
            ("STL006", "edgeMemory", "info", "Edge memory. Preserve the previous scan value in SCL."),
            ("STL007", "absoluteAddress", "info", "Absolute address. Identify the corresponding symbol for the SCL rewrite."),
            ("STL008", "statusWord", "info", "Status-word dependency. Express the triggering condition in SCL."),
            ("STL009", "mcr", "info", "Master control relay. Preserve the gated output behavior in SCL."),
            ("STL010", "undefinedLabel", "warning", "Undefined label. Resolve the jump target before rewriting in SCL.")
        };

        internal sealed class Symbols
        {
            internal bool Requested;
            internal readonly List<string> Tables = new List<string>();
            internal int SkippedFiles;
            private int eligible, resolved, ambiguous;
            private readonly Dictionary<string, SortedSet<string>> names = new Dictionary<string, SortedSet<string>>();

            private static string LookupAddress(string address) => address.EndsWith(":P", StringComparison.OrdinalIgnoreCase)
                ? address.Substring(0, address.Length - 2) : address;

            internal void Add(string address, string name)
            {
                string key = LookupAddress(Normalize(address, true));
                if (!names.TryGetValue(key, out var matches)) names[key] = matches = new SortedSet<string>(StringComparer.Ordinal);
                matches.Add(name);
            }

            internal void Resolve(string address, JsonObject? finding)
            {
                if (address.Length == 0 || "IQMPTC".IndexOf(address[0]) < 0) return;
                eligible++;
                if (!names.TryGetValue(LookupAddress(address), out var matches)) return;
                if (matches.Count == 1)
                {
                    resolved++;
                    if (finding != null) finding["symbol"] = matches.Min;
                }
                else
                {
                    ambiguous++;
                    if (finding != null) finding["symbolCandidates"] = Strings(matches.Take(5));
                }
            }

            internal JsonObject Summary() => new JsonObject {
                ["status"] = !Requested ? "notRequested" : Tables.Count == 0 ? "noTable" : "applied", ["tables"] = Strings(Tables),
                ["eligible"] = eligible, ["resolved"] = resolved, ["ambiguous"] = ambiguous, ["skippedFiles"] = SkippedFiles };
        }

        private static JsonArray Strings(IEnumerable<string> values) => new JsonArray(values.Select(s => (JsonNode)s).ToArray());

        private static string Normalize(string operand, bool german)
        {
            string address = Regex.Replace(operand.ToUpperInvariant(), @"[%\s]", "");
            return german ? TranslateArea(address) : address;
        }

        private static string TranslateArea(string address) =>
            GermanArea.Replace(address, m => m.Value switch { "PE" => "PI", "PA" => "PQ", "E" => "I", "A" => "Q", _ => "C" });

        private static bool IsGermanAddress(string operand)
        {
            string address = Normalize(operand, false);
            return GermanArea.IsMatch(address) && AbsoluteAddress.IsMatch(TranslateArea(address));
        }

        private static bool DetectGerman(Source source, string parameter)
        {
            Statement? german = null, international = null;
            foreach (var s in source.Blocks.SelectMany(b => b.Statements))
            {
                var marker = s.Source.TrimEnd('(').ToUpperInvariant();
                if (German.ContainsKey(marker) || !Jumps.Contains(marker) && (IsGermanAddress(s.Operand)
                    || s.Parameters?.Any(arg => IsGermanAddress(arg.Operand)) == true)) german ??= s;
                if (International.Contains(marker)) international ??= s;
                if (german != null && international != null)
                    throw new AdapterPreconditionException($"The STL source mixes German and international mnemonics ({german.Source} at line {german.Line}, " +
                        $"{international.Source} at line {international.Line}). Export it with one mnemonic setting.", parameter);
            }
            return german != null;
        }

        internal static string Analyze(string text, string parameter, Func<Symbols> readSymbols, MigrationFindings findings, JsonObject data)
        {
            var source = new Source(text);
            bool german = DetectGerman(source, parameter);
            var symbols = readSymbols();
            bool truncated = false;
            var blocks = new JsonArray();
            var notes = new JsonArray();
            var totals = new int[Rules.Length];
            foreach (var block in source.Blocks)
            {
                var counts = new int[Rules.Length];
                blocks.Add(AnalyzeBlock(source, block, german, symbols, findings, counts, notes, ref truncated));
                for (int i = 0; i < counts.Length; i++) totals[i] += counts[i];
            }
            data["mnemonics"] = german ? "german" : "international";
            data["stl"] = new JsonObject {
                ["blocks"] = blocks, ["riskCounts"] = RiskCounts(totals), ["symbolLookup"] = symbols.Summary(), ["notes"] = notes,
                ["truncated"] = truncated, ["notCovered"] = new JsonArray("semantics of the rewritten SCL", "JL jump-table targets beyond the listed JU lines",
                    "status-word and accumulator state across networks", "called blocks in other files", "classic symbol files (.sdf/.asc/.seq)") };
            var catalog = new JsonObject();
            foreach (var rule in Rules) catalog[rule.Id] = rule.Severity + ": " + rule.Message;
            return findings.Complete(data, "stl", source.Lines.Length, catalog,
                "Offline STL breakdown; the TIA compiler and a review of the rewritten SCL remain the verdict.", truncated);
        }

        private static JsonObject RiskCounts(int[] counts)
        {
            var result = new JsonObject();
            for (int i = 0; i < counts.Length; i++) result[Rules[i].Category] = counts[i];
            return result;
        }

        private static JsonObject AnalyzeBlock(Source source, Block block, bool german, Symbols symbols, MigrationFindings findings,
            int[] counts, JsonArray notes, ref bool truncated)
        {
            var networks = new JsonArray();
            foreach (var n in block.Networks) networks.Add(new JsonObject {
                ["index"] = n.Info.Index, ["title"] = n.Info.Title, ["line"] = n.Line, ["statements"] = n.StatementCount });
            var targets = new Dictionary<string, Statement>(StringComparer.Ordinal);
            var labels = new JsonArray();
            foreach (var s in block.Statements.Where(s => s.Label != null))
            {
                if (targets.ContainsKey(s.Label!))
                {
                    notes.Add($"Duplicate label {s.Label} at line {s.Line} in {block.Name}. Using the first definition.");
                    continue;
                }
                targets.Add(s.Label!, s);
                if (labels.Count == StructureLimit) truncated = true;
                else labels.Add(new JsonObject { ["name"] = s.Label, ["line"] = s.Line, ["network"] = s.Network });
            }

            var jumps = new JsonArray();
            var calls = new JsonArray();
            var undefined = new List<string>();
            var missing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in block.Statements)
            {
                string op = s.Source.ToUpperInvariant();
                if (German.TryGetValue(op.TrimEnd('('), out var mapped)) op = mapped + (op.EndsWith("(", StringComparison.Ordinal) ? "(" : "");
                void Report(int index, string operand, int line, string? address = null)
                {
                    var rule = Rules[index];
                    if (findings.Disabled.Contains(rule.Id)) return;
                    counts[index]++;
                    JsonObject? row = null;
                    if (findings.Retain(rule.Severity))
                    {
                        row = PlcDocumentationLogic.FindingJson(new PlcDocumentationLogic.LintFinding { Rule = rule.Id, Severity = rule.Severity,
                            Line = line, Text = MigrationFindings.Excerpt(source.Lines[line - 1]), Message = rule.Message });
                        row["category"] = rule.Category;
                        row["block"] = block.Name;
                        row["network"] = s.Network;
                        row["operand"] = operand;
                        findings.Add(row);
                    }
                    if (address != null) symbols.Resolve(address, row);
                }
                bool jump = Jumps.Contains(op);
                if (op is "JBI" or "JNBI" or "JO" or "JOS" or "JUO") Report(7, s.Operand, s.Line);
                if (!jump) ScanOperand(op, s.Operand, s.Line, german, Report);
                if (s.Callee != null)
                {
                    if (s.InstanceOperand != null && AbsoluteBlock.IsMatch(s.InstanceOperand)) Report(6, s.InstanceOperand, s.Line);
                    if (calls.Count == StructureLimit) truncated = true;
                    else calls.Add(new JsonObject { ["kind"] = op, ["name"] = s.Callee,
                        ["instance"] = s.InstanceOperand == null ? null : CallSymbol(s.InstanceOperand), ["line"] = s.Line });
                }
                if (s.Parameters != null)
                    foreach (var arg in s.Parameters) ScanOperand("", arg.Operand, arg.Line, german, Report);
                if (!jump || !LabelOperand.IsMatch(s.Operand)) continue;
                if (!targets.TryGetValue(s.Operand, out var target))
                {
                    if (missing.Add(s.Operand) && undefined.Count < StructureLimit) undefined.Add(s.Operand);
                    Report(9, s.Operand, s.Line);
                }
                if (jumps.Count == StructureLimit) truncated = true;
                else jumps.Add(new JsonObject { ["instruction"] = op, ["source"] = s.Source, ["label"] = s.Operand, ["line"] = s.Line,
                    ["network"] = s.Network, ["targetLine"] = target?.Line, ["targetNetwork"] = target?.Network,
                    ["backward"] = target != null && target.Line <= s.Line, ["crossNetwork"] = target != null && target.Network != s.Network });
            }
            return new JsonObject { ["name"] = block.Name, ["type"] = block.Type, ["number"] = block.Number, ["returnType"] = block.ReturnType,
                ["startLine"] = block.Start, ["endLine"] = block.End, ["networks"] = networks, ["labels"] = labels, ["jumps"] = jumps,
                ["undefinedLabels"] = Strings(undefined), ["calls"] = calls, ["riskCounts"] = RiskCounts(counts) };
        }

        private static void ScanOperand(string op, string operand, int line, bool german, Action<int, string, int, string?> report)
        {
            string masked = Quoted.Replace(operand, "\"\"");
            string address = Normalize(masked, german);
            var indirect = Brackets.Matches(masked).Cast<Match>().ToArray();
            void Add(int index) => report(index, operand, line, index == 6 ? address : null);

            if (op is "LAR1" or "LAR2" or "TAR1" or "TAR2" or "+AR1" or "+AR2" or "CAR" || indirect.Any(m => Register.IsMatch(m.Value))) Add(0);
            if (indirect.Any(m => !Register.IsMatch(m.Value))) Add(1);
            if (op is "OPN" or "CDB" || address is "DBNO" or "DINO" or "DBLG" or "DILG" || Regex.IsMatch(address, @"^DI[XBWD]\d+(?:\.[0-7])?$")) Add(2);
            if (Brackets.Replace(masked, "").IndexOf("P#", StringComparison.OrdinalIgnoreCase) >= 0) Add(3);
            if (op is "TAK" or "PUSH" or "POP" or "ENT" or "LEAVE") Add(4);
            if (op is "FP" or "FN") Add(5);
            if (AbsoluteAddress.IsMatch(address) || op is "CALL" or "UC" or "CC" && Regex.IsMatch(address, @"^S?F[BC]\d+$")) Add(6);
            if (address is "STW" or "BR" or "OV" or "OS" or "UO" or "==0" or "<>0" or ">0" or "<0" or ">=0" or "<=0") Add(7);
            if (op is "MCR(" or ")MCR" or "MCRA" or "MCRD") Add(8);
        }
    }
}
