using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static TiaMcp.Logic.ModelContextProtocol.OfflineAnalysisLogic;

namespace TiaMcp.Logic.ModelContextProtocol
{
    internal static partial class PlcSemanticHazardAnalyzer
    {
        private const string Deadend = "state-machine-deadend";
        private const string Identifier = @"(?:[\p{L}_]\w*|""(?:\$[^\n]|""""|[^""$\n])*"")";
        private static readonly Regex Lexeme = new Regex(
            @"(?<comment>//[^\n]*|\(\*[\s\S]*?(?:\*\)|\z)|/\*[\s\S]*?(?:\*/|\z))|'(?:\$[\s\S]|''|[^'$])*'|" +
            @"(?<region>REGION(?![\w.])(?:(?!\(\*|/\*)[^\n])*|END_REGION(?![\w.]))|" +
            @"(?<literal>(?:L?(?:TIME_OF_DAY|DATE_AND_TIME|TIME|TOD|DATE|DTL|DT|T|D)|S5T(?:IME)?)#[\w.:+-]+)|" +
            @"(?<number>(?:U?[SDL]?INT#[+-]?)?(?:16#[0-9A-F_]+|8#[0-7_]+|2#[01_]+|[0-9][0-9_]*))|" +
            @"(?<name>#?" + Identifier + @"(?:\." + Identifier + @")*)|:=|\.\.|\S", IgnoreCase);

        internal readonly struct Token
        {
            internal readonly string Text;
            internal readonly int Line, Index;
            internal readonly bool Name, Number, Region;
            internal Token(Match match, int line)
            {
                Text = match.Value;
                Line = line;
                Index = match.Index;
                Name = match.Groups["name"].Success;
                Number = match.Groups["number"].Success;
                Region = match.Groups["region"].Success;
            }
            internal bool Is(string text) => Text.Equals(text, StringComparison.OrdinalIgnoreCase);
            internal string VariableName(bool textSource) => textSource ? Text.TrimStart('#') : Text;
        }

        internal static List<Token> Tokens(NetworkInfo network, out string source, HashSet<string> gotoTargets)
        {
            var tokens = new List<Token>();
            var lines = network.OmittedCommentDelimiters is { } delimiters
                ? network.SourceLines.Select((text, i) => delimiters.TryGetValue(i, out var prefix) ? prefix + text : text).ToList()
                : network.SourceLines;
            source = string.Join("\n", lines);
            if (lines.Count == 0) return tokens;
            int line = 0, end = lines[0].Length;
            for (Match match = Lexeme.Match(source); match.Success; match = match.NextMatch())
            {
                if (match.Groups["comment"].Success) continue;
                while (match.Index > end) end += 1 + lines[++line].Length;
                var token = new Token(match, network.FileLineNumbers?[line] ?? line + 1);
                if (token.Name && tokens.Count > 0 && tokens[tokens.Count - 1].Is("GOTO") &&
                    token.Text[0] != '#' && token.Text[0] != '"' && !token.Text.Contains('.'))
                    gotoTargets.Add(token.Text);
                tokens.Add(token);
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

        private sealed class StateLabel(string text, decimal low, decimal high, int line, bool symbolic = false, bool undeclared = false)
        {
            internal readonly string Text = text;
            internal readonly decimal Low = low, High = high;
            internal readonly int Line = line;
            internal readonly bool Symbolic = symbolic, Undeclared = undeclared;
        }

        private sealed class Branch
        {
            internal readonly List<StateLabel> Labels = new();
            internal int Line, Position;
            internal bool AssignsState;
        }

        private sealed class StateCase
        {
            internal readonly List<Branch> Branches = new List<Branch>();
            internal readonly List<StateWrite> Jumps = new();
            internal string Variable = "", SkipReason = "";
            internal int Network, Line, Start, End = -1, LabelStart, IfDepth;
            internal bool HasElse;

            internal void Label(List<Token> tokens, string source, int colon)
            {
                int i = LabelStart;
                if (i < 0 || i >= colon) return;
                var branch = new Branch { Line = tokens[i].Line, Position = i };
                while (i < colon)
                {
                    int start = i, end = i;
                    while (end < colon && !tokens[end].Is(",")) end++;
                    bool numeric = Integer(tokens, ref i, end, out decimal low);
                    decimal high = low;
                    bool range = numeric && i < end && tokens[i].Is("..");
                    if (range)
                    {
                        i++;
                        numeric = Integer(tokens, ref i, end, out high) && high >= low;
                    }
                    numeric &= i == end;
                    if (!numeric || end == colon - 1 && tokens[end].Is(","))
                        SkipReason = "CASE label is not an integer literal, list or range.";
                    if (end > start)
                    {
                        string text = !numeric ? SourceText(tokens, source, start, end) : range
                            ? FormattableString.Invariant($"{low}..{high}") : low.ToString(CultureInfo.InvariantCulture);
                        branch.Labels.Add(new StateLabel(text, low, high, tokens[start].Line, !numeric));
                    }
                    i = end + 1;
                }
                if (branch.Labels.Count != 0) Branches.Add(branch);
            }

            internal void Assignment(StateWrite write)
            {
                if (write.Target.HasValue) Jumps.Add(write);
                else
                    SkipReason = "Assignment to the CASE variable has a non-literal target.";
                if (Branches.Count > 0 && !HasElse) Branches[Branches.Count - 1].AssignsState = true;
            }

            internal IEnumerable<Branch> NoExitBranches(ILookup<string, StateWrite> writes)
            {
                var assignments = writes[Variable];
                if (assignments.FirstOrDefault() is { } first && (first.Position < Start || assignments.Last().Position > End)) yield break;
                decimal idle = Branches.Min(b => b.Labels.Min(l => l.Low));
                foreach (var branch in Branches.Where(b => !b.AssignsState && b.Labels.All(l => l.Low != idle))) yield return branch;
            }
        }

        private sealed class StateWrite(string variable, int network, int position, int line, decimal? target,
            string source, int start, int end, StateCase? owner, Branch? branch)
        {
            internal readonly string Variable = variable;
            internal readonly int Network = network, Position = position, Line = line;
            internal readonly decimal? Target = target;
            internal readonly StateCase? Owner = owner;
            internal readonly Branch? Branch = branch;
            internal string ToText => source.Substring(start, end - start);
        }

        private static string SourceText(List<Token> tokens, string source, int start, int end)
        {
            if (start >= end) return "";
            var last = tokens[end - 1];
            return source.Substring(tokens[start].Index, last.Index + last.Text.Length - tokens[start].Index);
        }

        private static (List<StateCase> Cases, ILookup<string, StateWrite> Writes) ReadCaseModel(BlockDocument block, List<NetworkInfo> networks)
        {
            var cases = new List<StateCase>();
            var writes = new List<StateWrite>();
            int offset = 0;
            if (networks.Any(n => n.SourceLines.Any(line => line.IndexOf("CASE", StringComparison.OrdinalIgnoreCase) >= 0)))
            {
                var gotoTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tokenized = new List<(int Network, List<Token> Tokens, string Source)>();
                foreach (var network in networks)
                {
                    var tokens = Tokens(network, out string source, gotoTargets);
                    tokenized.Add((network.Index, tokens, source));
                }
                foreach (var part in tokenized)
                {
                    ReadCases(part.Tokens, part.Source, part.Network, offset, block.Format != "SimaticML", gotoTargets, cases, writes);
                    offset += part.Tokens.Count;
                }
            }
            return (cases, writes.ToLookup(w => w.Variable, StringComparer.OrdinalIgnoreCase));
        }

        private static IEnumerable<JsonObject> StateMachines(BlockDocument block, List<NetworkInfo> networks, JsonArray skipped)
        {
            var (cases, writes) = ReadCaseModel(block, networks);
            var byVariable = cases.ToLookup(c => c.Variable, StringComparer.OrdinalIgnoreCase);
            bool allSelectorsArePlainVariables = !byVariable.Contains(string.Empty);

            foreach (var machine in cases.Where(c => c.SkipReason.Length != 0))
            {
                var row = new JsonObject { ["blockName"] = block.BlockName, ["network"] = machine.Network, ["line"] = machine.Line,
                    ["reason"] = machine.SkipReason };
                if (machine.Variable.Length != 0) row["symbol"] = DisplaySymbol(machine.Variable, byVariable);
                skipped.Add(row);
            }
            foreach (var group in byVariable)
            {
                string symbol = DisplaySymbol(group.Key, byVariable);
                var evaluated = group.Where(c => c.SkipReason.Length == 0 && c.Branches.Count > 0);
                if (allSelectorsArePlainVariables && group.All(c => c.SkipReason.Length == 0))
                {
                    foreach (var finding in UndefinedTargets(block, symbol, evaluated)) yield return finding;
                }
                foreach (var finding in BranchesWithoutExit(block, symbol, evaluated, writes)) yield return finding;
            }
        }

        private static string DisplaySymbol(string variable, ILookup<string, StateCase> byVariable)
        {
            // Text SCL aliases are already merged. A separate SimaticML group can own the bare spelling.
            string bare = variable.TrimStart('#');
            return byVariable.Contains(bare) ? variable : bare;
        }

        private static IEnumerable<JsonObject> UndefinedTargets(BlockDocument block, string symbol, IEnumerable<StateCase> cases)
        {
            var labels = cases.SelectMany(c => c.Branches).SelectMany(b => b.Labels).OrderBy(l => l.Low).ToArray();
            var firstJumps = cases.Where(c => !c.HasElse).SelectMany(c => c.Jumps.Select(j => (j.Network, j.Position, j.Line, Target: j.Target!.Value)))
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
            ILookup<string, StateWrite> writes)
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

        private static void ReadCases(List<Token> tokens, string source, int network, int offset, bool textSource, HashSet<string> gotoTargets,
            List<StateCase> cases, List<StateWrite> writes)
        {
            var stack = new Stack<StateCase>();
            int parentheses = 0, semicolon = -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                Token token = tokens[i];
                if (token.Region)
                {
                    if (stack.Count > 0 && stack.Peek().LabelStart == i) stack.Peek().LabelStart = i + 1;
                    continue;
                }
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
                    var owners = stack.Where(c => c.Variable.Equals(variable, StringComparison.OrdinalIgnoreCase));
                    var inner = owners.FirstOrDefault();
                    int end = i + 1;
                    bool literal = Integer(tokens, ref end, tokens.Count, out decimal target) && end < tokens.Count && tokens[end].Is(";");
                    if (semicolon <= i)
                    {
                        semicolon = end;
                        while (semicolon < tokens.Count && !tokens[semicolon].Is(";")) semicolon++;
                    }
                    int start = i + 1 < tokens.Count ? tokens[i + 1].Index : source.Length;
                    int stop = semicolon > i + 1 ? tokens[semicolon - 1].Index + tokens[semicolon - 1].Text.Length : start;
                    var write = new StateWrite(variable, network, offset + i - 1, tokens[i - 1].Line, literal ? target : null,
                        source, start, stop, inner, inner?.HasElse == false ? inner.Branches.LastOrDefault() : null);
                    writes.Add(write);
                    // Audit findings consider every enclosing CASE. Diagram edges use only the innermost matching owner.
                    foreach (var owner in owners) owner.Assignment(write);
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
                        if (current.LabelStart != i - 1 || !gotoTargets.Contains(tokens[i - 1].Text))
                            current.Label(tokens, source, i);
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
