using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static TiaMcpServer.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcpServer.ModelContextProtocol
{
    internal static partial class PlcSemanticHazardAnalyzer
    {
        private const string Deadend = "state-machine-deadend";
        private const string Identifier = @"(?:[\p{L}_]\w*|""(?:\$[^\n]|""""|[^""$\n])*"")";
        private static readonly Regex Lexeme = new Regex(
            @"(?<comment>//[^\n]*|\(\*[\s\S]*?(?:\*\)|\z))|'(?:\$[\s\S]|''|[^'$])*'|" +
            @"(?<number>(?:U?[SDL]?INT#[+-]?)?(?:16#[0-9A-F_]+|8#[0-7_]+|2#[01_]+|[0-9][0-9_]*))|" +
            @"(?<name>#?" + Identifier + @"(?:\." + Identifier + @")*)|:=|\.\.|\S", IgnoreCase);

        private readonly struct Token
        {
            internal readonly string Text;
            internal readonly int Line;
            internal readonly bool Name, Number;
            internal Token(Match match, int line)
            {
                Text = match.Value;
                Line = line;
                Name = match.Groups["name"].Success;
                Number = match.Groups["number"].Success;
            }
            internal bool Is(string text) => Text.Equals(text, StringComparison.OrdinalIgnoreCase);
            internal string VariableName(bool textSource) => textSource ? Text.TrimStart('#') : Text;
        }

        private static List<Token> Tokens(NetworkInfo network)
        {
            var tokens = new List<Token>();
            var lines = network.OmittedCommentDelimiters is { } delimiters
                ? network.SourceLines.Select((text, i) => delimiters.TryGetValue(i, out var prefix) ? prefix + text : text).ToList()
                : network.SourceLines;
            if (lines.Count == 0) return tokens;
            int line = 0, end = lines[0].Length;
            for (Match match = Lexeme.Match(string.Join("\n", lines)); match.Success; match = match.NextMatch())
            {
                if (match.Groups["comment"].Success) continue;
                while (match.Index > end) end += 1 + lines[++line].Length;
                tokens.Add(new Token(match, network.FileLineNumbers?[line] ?? line + 1));
            }
            return tokens;
        }

        private static bool Integer(List<Token> tokens, ref int i, int end, out decimal value)
        {
            value = 0;
            int sign = 1;
            if (i < end && tokens[i].Text is "+" or "-") sign = tokens[i++].Text == "-" ? -1 : 1;
            if (i >= end || !tokens[i].Number) return false;
            string literal = tokens[i++].Text.Replace("_", "");
            if (char.IsLetter(literal[0])) literal = literal.Substring(literal.IndexOf('#') + 1);
            if (literal[0] is '+' or '-')
            {
                if (literal[0] == '-') sign = -sign;
                literal = literal.Substring(1);
            }
            int separator = literal.IndexOf('#');
            if (separator < 0)
            {
                if (!ulong.TryParse(literal, NumberStyles.None, CultureInfo.InvariantCulture, out ulong number)) return false;
                value = number;
            }
            else
            {
                int radix = int.Parse(literal.Substring(0, separator), CultureInfo.InvariantCulture);
                foreach (char digit in literal.Substring(separator + 1))
                {
                    int n = "0123456789ABCDEF".IndexOf(char.ToUpperInvariant(digit));
                    value = value * radix + n;
                    if (value > ulong.MaxValue) return false;
                }
            }
            value *= sign;
            return true;
        }

        private sealed class Branch
        {
            internal readonly List<(decimal Low, decimal High)> Labels = new List<(decimal, decimal)>();
            internal int Line, Position;
            internal bool AssignsState;
        }

        private sealed class StateCase
        {
            internal readonly List<Branch> Branches = new List<Branch>();
            internal readonly List<(decimal Target, int Line, int Position)> Jumps = new List<(decimal, int, int)>();
            internal string Variable = "", SkipReason = "";
            internal int Network, Line, Start, End = -1, LabelStart, IfDepth;
            internal bool HasElse;

            internal void Label(List<Token> tokens, int colon)
            {
                int i = LabelStart;
                if (i < 0 || i >= colon) return;
                var branch = new Branch { Line = tokens[i].Line, Position = i };
                while (i < colon)
                {
                    if (!Integer(tokens, ref i, colon, out decimal low)) break;
                    decimal high = low;
                    if (i < colon && tokens[i].Is(".."))
                    {
                        i++;
                        if (!Integer(tokens, ref i, colon, out high) || high < low) break;
                    }
                    branch.Labels.Add((low, high));
                    if (i == colon) { Branches.Add(branch); return; }
                    if (!tokens[i++].Is(",")) break;
                }
                SkipReason = "CASE label is not an integer literal, list or range.";
            }

            internal void Assignment(List<Token> tokens, int lhs)
            {
                int i = lhs + 2;
                if (!Integer(tokens, ref i, tokens.Count, out decimal target) || i >= tokens.Count || !tokens[i].Is(";"))
                    SkipReason = "Assignment to the CASE variable has a non-literal target.";
                else Jumps.Add((target, tokens[lhs].Line, lhs));
                if (Branches.Count > 0 && !HasElse) Branches[Branches.Count - 1].AssignsState = true;
            }

            internal IEnumerable<Branch> NoExitBranches(Dictionary<string, (int First, int Last)> writes)
            {
                if (writes.TryGetValue(Variable, out var span) && (span.First < Start || span.Last > End)) yield break;
                decimal idle = Branches.Min(b => b.Labels.Min(l => l.Low));
                foreach (var branch in Branches.Where(b => !b.AssignsState && b.Labels.All(l => l.Low != idle))) yield return branch;
            }
        }

        private static IEnumerable<JsonObject> StateMachines(BlockDocument block, List<NetworkInfo> networks, JsonArray skipped)
        {
            if (!networks.Any(n => n.SourceLines.Any(line => line.IndexOf("CASE", StringComparison.OrdinalIgnoreCase) >= 0))) yield break;
            var cases = new List<StateCase>();
            var writes = new Dictionary<string, (int First, int Last)>(StringComparer.OrdinalIgnoreCase);
            int offset = 0;
            foreach (var network in networks)
            {
                var tokens = Tokens(network);
                ReadCases(tokens, network.Index, offset, block.Format != "SimaticML", cases, writes);
                offset += tokens.Count;
            }
            var byVariable = cases.ToLookup(c => c.Variable, StringComparer.OrdinalIgnoreCase);
            bool allSelectorsArePlainVariables = !byVariable.Contains(string.Empty);
            string DisplaySymbol(string variable)
            {
                // Text SCL aliases are already merged. A separate SimaticML group can own the bare spelling.
                string bare = variable.TrimStart('#');
                return byVariable.Contains(bare) ? variable : bare;
            }

            foreach (var machine in cases.Where(c => c.SkipReason.Length != 0))
            {
                var row = new JsonObject { ["blockName"] = block.BlockName, ["network"] = machine.Network, ["line"] = machine.Line,
                    ["reason"] = machine.SkipReason };
                if (machine.Variable.Length != 0) row["symbol"] = DisplaySymbol(machine.Variable);
                skipped.Add(row);
            }
            foreach (var group in byVariable)
            {
                string symbol = DisplaySymbol(group.Key);
                var evaluated = group.Where(c => c.SkipReason.Length == 0 && c.Branches.Count > 0);
                if (allSelectorsArePlainVariables && group.All(c => c.SkipReason.Length == 0))
                {
                    foreach (var finding in UndefinedTargets(block, symbol, evaluated)) yield return finding;
                }
                foreach (var finding in BranchesWithoutExit(block, symbol, evaluated, writes)) yield return finding;
            }
        }

        private static IEnumerable<JsonObject> UndefinedTargets(BlockDocument block, string symbol, IEnumerable<StateCase> cases)
        {
            var labels = cases.SelectMany(c => c.Branches).SelectMany(b => b.Labels).OrderBy(l => l.Low).ToArray();
            var firstJumps = cases.Where(c => !c.HasElse).SelectMany(c => c.Jumps.Select(j => (c.Network, j.Position, j.Line, j.Target)))
                .OrderBy(j => j.Network).ThenBy(j => j.Position).GroupBy(j => j.Target).Select(g => g.First()).ToArray();
            var undefined = new HashSet<decimal>();
            int label = 0;
            foreach (decimal target in firstJumps.Select(j => j.Target).OrderBy(n => n))
            {
                while (label < labels.Length && labels[label].High < target) label++;
                if (label == labels.Length || target < labels[label].Low) undefined.Add(target);
            }
            foreach (var jump in firstJumps.Where(j => undefined.Contains(j.Target)))
                yield return Finding(block, Deadend, "warning", symbol,
                    "Assignment to " + symbol + " jumps to undefined state " + jump.Target.ToString(CultureInfo.InvariantCulture) + ".",
                    jump.Network, jump.Line);
        }

        private static IEnumerable<JsonObject> BranchesWithoutExit(BlockDocument block, string symbol, IEnumerable<StateCase> cases,
            Dictionary<string, (int First, int Last)> writes)
        {
            var branches = cases.SelectMany(c => c.NoExitBranches(writes).Select(b => (c.Network, Branch: b)))
                .OrderBy(b => b.Network).ThenBy(b => b.Branch.Position).ToArray();
            // Split only at label boundaries. Even a full-width integer range takes one interval until another label overlaps it.
            var boundaries = branches.SelectMany(b => b.Branch.Labels).SelectMany(l => new[] { l.Low, l.High + 1 }).Distinct().OrderBy(n => n).ToArray();
            var remaining = new SortedSet<(decimal Low, decimal High)>(boundaries.Zip(boundaries.Skip(1), (low, next) => (low, next - 1)));
            foreach (var entry in branches)
            {
                string text = TakeUnreportedLabels(entry.Branch, remaining);
                if (text.Length == 0) continue;
                yield return Finding(block, Deadend, "info", symbol,
                    "CASE branch " + text + " does not assign " + symbol + " and has no observed exit.", entry.Network, entry.Branch.Line);
            }
        }

        private static string TakeUnreportedLabels(Branch branch, SortedSet<(decimal Low, decimal High)> remaining)
        {
            var parts = new List<(decimal Low, decimal High)>();
            // Claim each interval once, including when several labels in this branch cover the same values.
            foreach (var label in branch.Labels.OrderBy(l => l.Low))
            {
                var covered = remaining.GetViewBetween((label.Low, decimal.MinValue), (label.High, decimal.MaxValue));
                foreach (var part in covered.ToArray())
                {
                    remaining.Remove(part);
                    int last = parts.Count - 1;
                    if (last >= 0 && parts[last].High + 1 == part.Low) parts[last] = (parts[last].Low, part.High);
                    else parts.Add(part);
                }
            }
            return string.Join(",", parts.Select(l => l.Low == l.High
                ? l.Low.ToString(CultureInfo.InvariantCulture) : FormattableString.Invariant($"{l.Low}..{l.High}")));
        }

        private static void ReadCases(List<Token> tokens, int network, int offset, bool textSource, List<StateCase> cases,
            Dictionary<string, (int First, int Last)> writes)
        {
            var stack = new Stack<StateCase>();
            int parentheses = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                Token token = tokens[i];
                if (token.Is("(")) parentheses++;
                if (token.Is(")")) parentheses--;
                if (parentheses != 0) continue; // A named call argument is not a state assignment.
                if (token.Is("CASE"))
                {
                    var machine = new StateCase { Start = offset + i, Line = token.Line, Network = network, LabelStart = -1 };
                    if (i + 2 < tokens.Count && tokens[i + 1].Name && tokens[i + 2].Is("OF"))
                    {
                        machine.Variable = tokens[i + 1].VariableName(textSource);
                        i += 2;
                        machine.LabelStart = i + 1;
                    }
                    else machine.SkipReason = "CASE selector is not a plain variable.";
                    stack.Push(machine); // Even an unrecognized selector owns its labels and ELSE.
                    continue;
                }
                if (token.Is(":=") && i > 0 && tokens[i - 1].Name)
                {
                    string variable = tokens[i - 1].VariableName(textSource);
                    int position = offset + i - 1;
                    writes[variable] = (writes.TryGetValue(variable, out var span) ? span.First : position, position);
                    foreach (var owner in stack.Where(c => c.Variable.Equals(variable, StringComparison.OrdinalIgnoreCase))) owner.Assignment(tokens, i - 1);
                    if (stack.Count != 0) stack.Peek().LabelStart = -1;
                }
                if (stack.Count == 0) continue;
                var current = stack.Peek();
                switch (token.Text.ToUpperInvariant())
                {
                    case "END_CASE":
                        stack.Pop();
                        current.End = offset + i;
                        cases.Add(current);
                        break;
                    case "IF": current.IfDepth++; break;
                    case "END_IF": current.IfDepth--; break;
                    case "ELSE" when current.IfDepth == 0: current.HasElse = true; break;
                    case ":" when current.Variable.Length != 0 && current.LabelStart >= 0 && current.IfDepth == 0 && !current.HasElse:
                        current.Label(tokens, i);
                        current.LabelStart = i + 1;
                        break;
                    case ";": current.LabelStart = i + 1; break;
                }
            }
            foreach (var unfinished in stack)
            {
                unfinished.SkipReason = FormattableString.Invariant($"CASE starting on line {unfinished.Line} is missing END_CASE.");
                cases.Add(unfinished);
            }
        }
    }
}
