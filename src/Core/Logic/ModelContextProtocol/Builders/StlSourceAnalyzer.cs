using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.ModelContextProtocol
{
    internal static partial class StlSourceAnalyzer
    {
        private const RegexOptions Syntax = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex Declaration = new Regex(
            @"^(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE)\s+" +
            @"(?:""([^""]+)""|(FB|FC|OB|DB|UDT)\s*(\d+)\b|([\w]+))(?:\s*:\s*([^;{]+))?", Syntax);
        private static readonly Regex Label = new Regex(@"^([A-Za-z_][A-Za-z0-9_]*)\s*:(?!=)\s*");
        private static readonly Regex Instruction = new Regex(@"^(\S+)\s*(.*)$");
        private static readonly Regex EndDirective =
            new Regex(@"^END_(?:FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE|NETWORK|VAR|STRUCT)\s*;?$", Syntax);
        internal static readonly Regex NetworkTitle = new Regex(@"^TITLE\s*=\s*(.*)$", Syntax);
        private const string CallName = @"(?:""[^""]+""|(?:S?F[BC]|D[BI])\s*\d+\b(?!\.)|[#\w.]+)";
        private static readonly Regex CallTarget = new Regex("^(" + CallName + @")(?:\s*,\s*(" + CallName + "))?", Syntax);
        private static readonly Regex AbsoluteBlock = new Regex(@"^(?:S?F[BC]|D[BI])\s*\d+$", Syntax);

        private static string CallSymbol(string operand) =>
            AbsoluteBlock.IsMatch(operand) ? Regex.Replace(operand, @"\s", "").ToUpperInvariant() : operand.Trim('"');

        internal sealed class Block
        {
            internal string Name = "", Type = "fragment", EndKeyword = "";
            internal int? Number;
            internal string? ReturnType;
            internal int Start, End, Begin;
            internal bool HasCode => Type == "fragment" || Type == "FB" || Type == "FC" || Type == "OB";
            internal readonly List<Network> Networks = new List<Network>();
            internal readonly List<Statement> Statements = new List<Statement>();
        }

        internal sealed class Network
        {
            internal int Line, StatementCount, CommentLines;
            internal readonly OfflineAnalysisLogic.NetworkInfo Info = new OfflineAnalysisLogic.NetworkInfo
                { Language = "STL", FileLineNumbers = new List<int>() };
        }

        internal sealed class Statement
        {
            internal string Source = "", Operand = "";
            internal string? Label, Callee, InstanceOperand;
            internal int Line, Network;
            internal List<(int Line, string Operand)>? Parameters;
        }

        internal sealed class Source
        {
            internal readonly string[] Lines;
            private readonly string[] code;
            private readonly bool[] comments;
            internal readonly List<Block> Blocks = new List<Block>();

            internal Block SelectedBlock => Blocks.FirstOrDefault(b => b.HasCode) ?? Blocks[0];

            internal Source(string text)
            {
                Lines = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
                code = new string[Lines.Length];
                comments = new bool[Lines.Length];
                var comment = OfflineAnalysisLogic.BlockComment.None;
                bool attribute = false;
                Block? current = null;
                for (int i = 0; i < Lines.Length; i++)
                {
                    var line = OfflineAnalysisLogic.StripComments(Lines[i], ref comment, out var commentText, simaticSd: true).Trim();
                    comments[i] = commentText.Length > 0;
                    if (attribute || line.StartsWith("{", StringComparison.Ordinal))
                    {
                        attribute = line.IndexOf('}') < 0;
                        line = "";
                    }
                    code[i] = line;
                    var decl = Declaration.Match(line);
                    if (decl.Success)
                    {
                        if (current != null) current.End = i;
                        current = StartBlock(decl, i + 1);
                        Blocks.Add(current);
                    }
                    else if (current != null)
                    {
                        if (line.TrimEnd(';').Equals(current.EndKeyword, StringComparison.OrdinalIgnoreCase))
                        {
                            current.End = i + 1;
                            current = null;
                        }
                        else if (current.Begin == 0 && line.Equals("BEGIN", StringComparison.OrdinalIgnoreCase)) current.Begin = i + 1;
                    }
                }
                if (Blocks.Count == 0) Blocks.Add(new Block { Start = 1, End = Lines.Length });
                foreach (var block in Blocks.Where(b => b.HasCode)) ReadNetworks(block);
            }

            private Block StartBlock(Match decl, int line)
            {
                string keyword = decl.Groups[1].Value.ToUpperInvariant();
                bool absolute = decl.Groups[3].Success;
                return new Block
                {
                    Name = absolute ? decl.Groups[3].Value.ToUpperInvariant() + decl.Groups[4].Value
                        : decl.Groups[2].Success ? decl.Groups[2].Value : decl.Groups[5].Value,
                    Number = absolute && int.TryParse(decl.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null,
                    Type = keyword switch { "FUNCTION_BLOCK" => "FB", "FUNCTION" => "FC", "ORGANIZATION_BLOCK" => "OB",
                        "DATA_BLOCK" => "GlobalDB", _ => "PlcStruct" },
                    ReturnType = keyword == "FUNCTION" && decl.Groups[6].Success ? decl.Groups[6].Value.Trim() : null,
                    Start = line, End = Lines.Length, EndKeyword = "END_" + keyword
                };
            }

            private static Network NewNetwork(Block block, int line)
            {
                var network = new Network { Line = line };
                network.Info.Index = block.Networks.Count + 1;
                block.Networks.Add(network);
                return network;
            }

            private void ReadNetworks(Block block)
            {
                bool fragment = block.Type == "fragment";
                if (!fragment && block.Begin == 0) return;
                Network? network = fragment ? NewNetwork(block, 1) : null;
                int end = block.End;
                if (!fragment && code[end - 1].TrimEnd(';').Equals(block.EndKeyword, StringComparison.OrdinalIgnoreCase)) end--;
                for (int i = block.Begin; i < end; i++)
                {
                    string line = code[i];
                    if (line.Equals("BEGIN", StringComparison.OrdinalIgnoreCase) || EndDirective.IsMatch(line)) continue;
                    if (line.Equals("NETWORK", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!fragment) network = NewNetwork(block, i + 1);
                        continue;
                    }
                    var title = NetworkTitle.Match(line);
                    if (title.Success)
                    {
                        if (network != null) network.Info.Title = title.Groups[1].Value.Trim();
                        continue;
                    }
                    if (line.Length == 0 && network == null) continue;
                    network ??= NewNetwork(block, i + 1);
                    AddSource(network, i);
                    var body = line.TrimEnd(';').TrimEnd();
                    if (body.Length == 0) continue;
                    var label = Label.Match(body);
                    var statement = new Statement { Line = i + 1, Network = network.Info.Index };
                    if (label.Success)
                    {
                        statement.Label = label.Groups[1].Value;
                        body = body.Substring(label.Length);
                    }
                    var instruction = Instruction.Match(body);
                    statement.Source = instruction.Groups[1].Value;
                    statement.Operand = instruction.Groups[2].Value.Trim();
                    block.Statements.Add(statement);
                    if (!instruction.Success) continue;
                    network.StatementCount++;
                    if (IsCall(statement.Source)) ReadCall(statement, network, ref i, end);
                }
            }

            private void AddSource(Network network, int index)
            {
                string raw = Lines[index].Trim();
                if (code[index].Length == 0 && !comments[index]) return;
                network.Info.SourceLines.Add(raw);
                network.Info.FileLineNumbers!.Add(index + 1);
                if (comments[index]) network.CommentLines++;
            }

            private static bool IsCall(string mnemonic) => mnemonic.Equals("CALL", StringComparison.OrdinalIgnoreCase)
                || mnemonic.Equals("UC", StringComparison.OrdinalIgnoreCase) || mnemonic.Equals("CC", StringComparison.OrdinalIgnoreCase);

            private void ReadCall(Statement statement, Network network, ref int index, int end)
            {
                var target = CallTarget.Match(statement.Operand);
                if (!target.Success) return;
                statement.Callee = CallSymbol(target.Groups[1].Value);
                if (target.Groups[2].Success) statement.InstanceOperand = target.Groups[2].Value;
                string rest = statement.Operand.Substring(target.Length).TrimStart();
                statement.Operand = target.Groups[1].Value;
                if (rest.Length == 0 && !code[index].EndsWith(";", StringComparison.Ordinal)
                    && index + 1 < end && code[index + 1].StartsWith("(", StringComparison.Ordinal))
                {
                    rest = code[++index];
                    AddSource(network, index);
                }
                if (!rest.StartsWith("(", StringComparison.Ordinal)) return;

                var operand = new StringBuilder();
                bool readingOperand = false;
                int depth = 1, bracket = 0, operandLine = index + 1;
                char quote = '\0';
                statement.Parameters = new List<(int, string)>();
                for (int pos = 1; ; pos++)
                {
                    if (pos == rest.Length)
                    {
                        if (index + 1 >= end || code[index + 1].Equals("NETWORK", StringComparison.OrdinalIgnoreCase)) break;
                        rest = code[++index];
                        AddSource(network, index);
                        if (operand.Length > 0) operand.Append(' ');
                        pos = -1;
                        continue;
                    }
                    char ch = rest[pos];
                    if (quote != '\0')
                    {
                        if (ch == '$' && pos + 1 < rest.Length)
                        {
                            if (readingOperand) operand.Append(ch).Append(rest[pos + 1]);
                            pos++;
                            continue;
                        }
                        if (ch == quote) quote = '\0';
                    }
                    else if (ch == '\'' || ch == '"') quote = ch;
                    else if (ch == '(') depth++;
                    else if (ch == ')') depth--;
                    else if (ch == '[') bracket++;
                    else if (ch == ']') bracket--;
                    if (quote == '\0' && (depth == 0 || depth == 1 && bracket == 0 && ch == ','))
                    {
                        if (operand.Length > 0) statement.Parameters.Add((operandLine, operand.ToString().TrimEnd()));
                        if (depth == 0) break;
                        operand.Clear();
                        readingOperand = false;
                        continue;
                    }
                    if (!readingOperand && quote == '\0' && depth == 1 && bracket == 0 && pos + 1 < rest.Length
                        && (ch == ':' && rest[pos + 1] == '=' || ch == '=' && rest[pos + 1] == '>'))
                    {
                        readingOperand = true;
                        pos++;
                        continue;
                    }
                    if (!readingOperand || operand.Length == 0 && char.IsWhiteSpace(ch)) continue;
                    if (operand.Length == 0) operandLine = index + 1;
                    operand.Append(ch);
                }
            }
        }
    }
}
