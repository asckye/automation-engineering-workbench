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
                tokens.Add(new Token(match, line + 1));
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
            internal int Line;
            internal string Text = "";
            internal bool AssignsState;
        }

        private sealed class StateCase
        {
            internal readonly List<Branch> Branches = new List<Branch>();
            internal readonly List<(decimal Target, int Line)> Jumps = new List<(decimal, int)>();
            internal string Variable = "", SkipReason = "";
            internal int Network, Line, Start, End, LabelStart, IfDepth;
            internal bool HasElse;

            internal void Label(List<Token> tokens, int colon)
            {
                int i = LabelStart;
                if (i < 0 || i >= colon) return;
                var branch = new Branch { Line = tokens[i].Line, Text = string.Concat(tokens.GetRange(i, colon - i).Select(t => t.Text)) };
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
                else Jumps.Add((target, tokens[lhs].Line));
                if (Branches.Count > 0 && !HasElse) Branches[Branches.Count - 1].AssignsState = true;
            }

            internal IEnumerable<JsonObject> Findings(BlockDocument block, bool outsideWrite, JsonArray skipped)
            {
                string symbol = Variable.TrimStart('#');
                if (SkipReason.Length != 0)
                {
                    skipped.Add(new JsonObject { ["blockName"] = block.BlockName, ["network"] = Network, ["line"] = Line,
                        ["symbol"] = symbol, ["reason"] = SkipReason });
                    yield break;
                }
                if (Branches.Count == 0) yield break;
                var labels = Branches.SelectMany(b => b.Labels).OrderBy(l => l.Low).ToArray();
                if (!HasElse)
                {
                    // Compare ordered targets with label intervals without expanding a range into its individual states.
                    var undefined = new HashSet<decimal>();
                    int label = 0;
                    foreach (decimal target in Jumps.Select(j => j.Target).Distinct().OrderBy(n => n))
                    {
                        while (label < labels.Length && labels[label].High < target) label++;
                        if (label == labels.Length || target < labels[label].Low) undefined.Add(target);
                    }
                    foreach (var jump in Jumps.Where(j => undefined.Contains(j.Target)))
                        yield return Finding(block, Deadend, "warning", symbol,
                            "Assignment to " + Variable + " jumps to undefined state " + jump.Target.ToString(CultureInfo.InvariantCulture) + ".",
                            Network, jump.Line);
                }
                decimal idle = labels[0].Low;
                if (!outsideWrite)
                    foreach (var branch in Branches.Where(b => !b.AssignsState && b.Labels.All(l => l.Low != idle)))
                        yield return Finding(block, Deadend, "info", symbol,
                            "CASE branch " + branch.Text + " does not assign " + Variable + " and has no observed exit.", Network, branch.Line);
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
                ReadCases(tokens, network.Index, offset, cases, writes);
                offset += tokens.Count;
            }
            foreach (var machine in cases)
            {
                bool outside = writes.TryGetValue(machine.Variable, out var span) && (span.First < machine.Start || span.Last > machine.End);
                foreach (var finding in machine.Findings(block, outside, skipped)) yield return finding;
            }
        }

        private static void ReadCases(List<Token> tokens, int network, int offset, List<StateCase> cases,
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
                        machine.Variable = tokens[i + 1].Text;
                        i += 2;
                        machine.LabelStart = i + 1;
                    }
                    stack.Push(machine); // Even an unrecognized selector owns its labels and ELSE.
                    continue;
                }
                if (token.Is(":=") && i > 0 && tokens[i - 1].Name)
                {
                    string variable = tokens[i - 1].Text;
                    int position = offset + i - 1;
                    writes[variable] = (writes.TryGetValue(variable, out var span) ? span.First : position, position);
                    foreach (var owner in stack.Where(c => tokens[i - 1].Is(c.Variable))) owner.Assignment(tokens, i - 1);
                    if (stack.Count != 0) stack.Peek().LabelStart = -1;
                }
                if (stack.Count == 0) continue;
                var current = stack.Peek();
                switch (token.Text.ToUpperInvariant())
                {
                    case "END_CASE":
                        stack.Pop();
                        current.End = offset + i;
                        if (current.Variable.Length != 0) cases.Add(current);
                        break;
                    case "IF": current.IfDepth++; break;
                    case "END_IF": current.IfDepth--; break;
                    case "ELSE" when current.IfDepth == 0: current.HasElse = true; break;
                    case ":" when current.LabelStart >= 0 && current.IfDepth == 0 && !current.HasElse:
                        current.Label(tokens, i);
                        current.LabelStart = i + 1;
                        break;
                    case ";": current.LabelStart = i + 1; break;
                }
            }
        }
    }
}
