using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.Siemens
{
    internal static class UnifiedScriptHints
    {
        private const string Trace = "HMIRuntime.Trace(<text>)";
        private static readonly (string Id, string Category, string Message, string? Equivalent, string Status)[] Rules =
        {
            ("UJS001", "classicTagAccess", "Classic SmartTags access. Check the tag name and access direction.", null, "documented"),
            ("UJS002", "classicScreenObject", "Classic WinCC screen-object access. Verify the screen and item in the Unified runtime.", null, "none"),
            ("UJS003", "vbscriptRelease", "VBScript object release. JavaScript manages the object's lifetime.",
                "remove the statement (JavaScript releases objects)", "javascript"),
            ("UJS004", "vbscriptDialog", "VBScript message box. Use trace output only for diagnostics. Verify a separate UI replacement for dialogs.",
                Trace, "documented"),
            ("UJS005", "browserDom", "Browser DOM object. Review this reference for the WinCC Unified runtime scripting object model.", null, "none"),
            ("UJS006", "browserDialog", "Browser alert. Use trace for diagnostics only. Verify any dialog replacement.", Trace, "documented"),
            ("UJS007", "vbscriptSyntax", "VBScript declaration or terminator. Rewrite the declaration or control structure in JavaScript.", null, "none")
        };

        private static readonly Regex Pattern = new Regex(
            @"(?<UJS001>\bSmartTags\s*\()|(?<UJS002>\bHMIRuntime\s*\.\s*Screens\s*\(|\.\s*ScreenItems\s*\()" +
            @"|^[^\S\r\n]*(?<UJS003>(?i:Set[^\S\r\n]+[A-Za-z_]\w*[^\S\r\n]*=[^\S\r\n]*Nothing\b))|(?<UJS004>(?i:\bMsgBox\b))" +
            @"|(?<UJS005>(?<![\w.$])(?:document|window)\s*\.)|(?<UJS006>(?<![\w.$])alert\s*\()" +
            @"|^[^\S\r\n]*(?<UJS007>(?i:Dim\s|End[^\S\r\n]+(?:If|Sub|Function)\b))",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);
        private static readonly Regex Literal = new Regex(@"^\s*(?:""([^""]*)""|'([^']*)')\s*$");
        // Walk back from SmartTags across any dotted qualifier. An operand before ++ or -- makes it postfix.
        private const string IdentifierPart = @"\w$\u200C\u200D";
        private static readonly Regex PrefixUpdate = new Regex(
            @"(?<![" + IdentifierPart + @")\]]\s*)(?:\+\+|--)\s*(?:[" + IdentifierPart + @"]+\s*\.\s*)*\G", RegexOptions.RightToLeft);
        private static readonly Regex CompoundAssignment = new Regex(@"\G(?:[+\-*/%&|^]|<<|>>|>>>|\*\*|\?\?|&&|\|\|)=");

        internal static string Mask(string text, out Dictionary<int, int> closing)
        {
            char[] masked = text.ToCharArray();
            var open = new Stack<int>();
            // True marks an interpolation. False marks an ordinary brace inside its expression.
            var templateBraces = new Stack<bool>();
            closing = new Dictionary<int, int>();
            char quote = '\0';
            bool escaped = false, lineComment = false, blockComment = false;
            for (int i = 0; i < masked.Length; i++)
            {
                char ch = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (ch == '\r' || ch == '\n')
                {
                    lineComment = false;
                    if (quote != '`') quote = '\0';
                    escaped = false;
                    continue;
                }
                if (lineComment) masked[i] = ' ';
                else if (blockComment)
                {
                    masked[i] = ' ';
                    if (ch == '*' && next == '/') { masked[++i] = ' '; blockComment = false; }
                }
                else if (quote != '\0')
                {
                    if (!escaped && ch == quote) quote = '\0';
                    else if (quote == '`' && !escaped && ch == '$' && next == '{')
                    {
                        templateBraces.Push(true);
                        quote = '\0';
                        i++;
                    }
                    else masked[i] = ' ';
                    escaped = !escaped && ch == '\\';
                }
                else if (ch == '/' && (next == '/' || next == '*'))
                {
                    lineComment = next == '/';
                    blockComment = next == '*';
                    masked[i] = ' ';
                    masked[++i] = ' ';
                }
                else if (ch == '\'' || ch == '"' || ch == '`') quote = ch;
                else if (ch == '{' && templateBraces.Count > 0) templateBraces.Push(false);
                else if (ch == '}' && templateBraces.Count > 0)
                {
                    if (templateBraces.Pop()) quote = '`';
                }
                else if (ch == '(') open.Push(i);
                else if (ch == ')' && open.Count > 0) closing.Add(open.Pop(), i);
            }
            return new string(masked);
        }

        private enum TagAccess { Read, Write, Update }

        private static bool IsIncrementOrDecrement(string code, int start) =>
            start >= 0 && start + 1 < code.Length && code[start] is '+' or '-' && code[start] == code[start + 1];

        private static TagAccess AccessDirection(string code, int start, int end)
        {
            if (PrefixUpdate.IsMatch(code, start)) return TagAccess.Update;

            int next = end + 1;
            bool sameLine = true;
            while (next < code.Length && char.IsWhiteSpace(code[next]))
            {
                if (code[next] is '\r' or '\n' or '\u2028' or '\u2029') sameLine = false;
                next++;
            }
            if (next == code.Length) return TagAccess.Read;
            char second = next + 1 < code.Length ? code[next + 1] : '\0';
            if (sameLine && IsIncrementOrDecrement(code, next) || CompoundAssignment.IsMatch(code, next))
                return TagAccess.Update;
            return code[next] == '=' && second != '=' && second != '>' ? TagAccess.Write : TagAccess.Read;
        }

        internal static IEnumerable<JsonObject> Hints(string text)
        {
            var masked = Mask(text, out var closing);
            foreach (var hint in Hints(text, masked, closing)) yield return hint;
        }

        // masked and closing are Mask(text)'s result, for callers that also use the masked text.
        internal static IEnumerable<JsonObject> Hints(string text, string masked, Dictionary<int, int> closing)
        {
            int line = 1, lineStart = 0, cursor = 0, screenLine = 0;
            foreach (Match m in Pattern.Matches(masked))
            {
                var rule = Rules.First(r => m.Groups[r.Id].Success);
                var found = m.Groups[rule.Id];
                for (; cursor < found.Index; cursor++)
                    if (text[cursor] == '\n') { line++; lineStart = cursor + 1; }
                if (rule.Id == "UJS002")
                {
                    if (line == screenLine) continue;
                    screenLine = line;
                }
                string? equivalent = rule.Equivalent;
                string status = rule.Status;
                string message = rule.Message;
                if (rule.Id == "UJS001")
                {
                    int paren = found.Index + found.Length - 1;
                    string name = "<name>";
                    var access = TagAccess.Read;
                    if (closing.TryGetValue(paren, out int end))
                    {
                        access = AccessDirection(masked, found.Index, end);
                        if (access == TagAccess.Read)
                        {
                            var literal = Literal.Match(masked, paren + 1, end - paren - 1);
                            if (literal.Success)
                            {
                                var content = literal.Groups[literal.Groups[1].Success ? 1 : 2];
                                name = text.Substring(content.Index, content.Length);
                                if (literal.Groups[2].Success)
                                    name = Regex.Replace(name, @"\\.|""", m => m.Value == "\"" ? "\\\"" : m.Value);
                            }
                        }
                    }
                    if (access == TagAccess.Update) message = "Classic SmartTags update. Read the current tag value, then write the updated value.";
                    if (access != TagAccess.Read) status = "none";
                    else equivalent = "Tags(\"" + name + "\").Read()";
                }
                yield return new JsonObject { ["rule"] = rule.Id, ["category"] = rule.Category, ["line"] = line,
                    ["column"] = found.Index - lineStart + 1, ["match"] = text.Substring(found.Index, found.Length), ["message"] = message,
                    ["unifiedEquivalent"] = equivalent, ["equivalentStatus"] = status };
            }
        }

        internal static JsonArray Scan(string text) => new JsonArray(Hints(text ?? "").Cast<JsonNode>().ToArray());

        internal static JsonObject RuleCatalog()
        {
            var catalog = new JsonObject();
            foreach (var rule in Rules) catalog[rule.Id] = (rule.Id == "UJS007" ? "info: " : "warning: ") + rule.Message;
            return catalog;
        }
    }
}
