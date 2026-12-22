using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>
    /// SCL StructuredText/v4 XML 片段构造器。
    /// 第一版只覆盖 IF/ELSE、赋值、局部变量、常量和换行缩进，先服务最小可验证用例。
    /// </summary>
    public sealed class StructuredTextXmlBuilder
    {
        private int _uid;
        private readonly StringBuilder _xml = new StringBuilder();

        public StructuredTextXmlBuilder(int firstUid = 21)
        {
            _uid = firstUid;
        }

        public StructuredTextXmlBuilder Token(string text)
        {
            _xml.Append("<Token Text=\"").Append(Escape(text)).Append("\" UId=\"").Append(Next()).AppendLine("\" />");
            return this;
        }

        public StructuredTextXmlBuilder Blank(int count = 1)
        {
            if (count <= 1)
                _xml.Append("<Blank UId=\"").Append(Next()).AppendLine("\" />");
            else
                _xml.Append("<Blank Num=\"").Append(count).Append("\" UId=\"").Append(Next()).AppendLine("\" />");
            return this;
        }

        public StructuredTextXmlBuilder NewLine()
        {
            _xml.Append("<NewLine UId=\"").Append(Next()).AppendLine("\" />");
            return this;
        }

        public StructuredTextXmlBuilder LocalVariable(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("An SCL local-variable name must not be empty.", nameof(name));
            return LocalVariable(new[] { name });
        }

        // 局部变量多段路径：用于多实例 FB 输出 (#trig.Q) / 局部 STRUCT 成员等。
        // V21 schema 要求 Symbol 中各 Component 之间用 <Token Text="."/> 分隔。
        public StructuredTextXmlBuilder LocalVariable(params string[] components)
        {
            if (components == null || components.Length == 0)
                throw new ArgumentException("An SCL local-variable name must not be empty.", nameof(components));
            foreach (var c in components)
            {
                if (string.IsNullOrWhiteSpace(c))
                    throw new ArgumentException("An SCL local-variable path segment must not be empty.", nameof(components));
                Refuse(LocalSegmentProblem(c));
            }

            _xml.Append("<Access Scope=\"LocalVariable\" UId=\"").Append(Next()).AppendLine("\">");
            _xml.Append("<Symbol UId=\"").Append(Next()).AppendLine("\">");
            for (var i = 0; i < components.Length; i++)
            {
                if (i > 0)
                    _xml.Append("<Token Text=\".\" UId=\"").Append(Next()).AppendLine("\" />");
                _xml.Append("<Component Name=\"").Append(Escape(components[i])).Append("\" UId=\"").Append(Next()).AppendLine("\" />");
            }
            _xml.AppendLine("</Symbol>");
            _xml.AppendLine("</Access>");
            return this;
        }

        // 全局变量访问：支持单段（"I_Start"）或多段路径（"DB_Motor.Speed" → ["DB_Motor","Speed"]）。
        // V21 schema 要求 Symbol 中各 Component 之间用 <Token Text="."/> 分隔；单段全局通常带
        // <BooleanAttribute Name="HasQuotes">true</BooleanAttribute> 标记是 quoted 写法。
        public StructuredTextXmlBuilder GlobalVariable(params string[] components)
        {
            if (components == null || components.Length == 0)
                throw new ArgumentException("An SCL global-variable name must not be empty.", nameof(components));
            foreach (var c in components)
                if (string.IsNullOrWhiteSpace(c))
                    throw new ArgumentException("An SCL global-variable path segment must not be empty.", nameof(components));

            _xml.Append("<Access Scope=\"GlobalVariable\" UId=\"").Append(Next()).AppendLine("\">");
            _xml.Append("<Symbol UId=\"").Append(Next()).AppendLine("\">");
            for (var i = 0; i < components.Length; i++)
            {
                if (i > 0)
                    _xml.Append("<Token Text=\".\" UId=\"").Append(Next()).AppendLine("\" />");
                if (i == 0 && components.Length == 1)
                {
                    // 单段全局：含 HasQuotes 标记
                    _xml.Append("<Component Name=\"").Append(Escape(components[i])).Append("\" UId=\"").Append(Next()).AppendLine("\">");
                    _xml.Append("<BooleanAttribute Name=\"HasQuotes\" UId=\"").Append(Next()).AppendLine("\">true</BooleanAttribute>");
                    _xml.AppendLine("</Component>");
                }
                else
                {
                    _xml.Append("<Component Name=\"").Append(Escape(components[i])).Append("\" UId=\"").Append(Next()).AppendLine("\" />");
                }
            }
            _xml.AppendLine("</Symbol>");
            _xml.AppendLine("</Access>");
            return this;
        }

        // 智能 Symbol：根据 TIA 约定自动决定 scope。支持的输入形式：
        //   "I_Start"           → 全局变量, 单段
        //   "DB.member"         → 全局变量, 多段（整体被引号包裹）
        //   "DB".member         → 全局变量, 多段（仅 DB 名带引号；TIA SCL 文本常见）
        //   "DB.m1".m2          → 全局变量, 多段（部分带引号）
        //   var / #var          → 局部变量, 单段
        //   #trig.Q / var.m     → 局部变量, 多段
        // 规则：只要原输入含有 "，就视为全局；点号一律按段拆。
        public StructuredTextXmlBuilder Symbol(string nameSpec)
        {
            if (string.IsNullOrWhiteSpace(nameSpec))
                throw new ArgumentException("An SCL variable name must not be empty.", nameof(nameSpec));
            Refuse(SymbolProblem(nameSpec));
            var parts = SymbolParts(nameSpec, out bool global);
            return global ? GlobalVariable(parts) : LocalVariable(parts);
        }

        private static string[] SymbolParts(string nameSpec, out bool global)
        {
            var trimmed = nameSpec.Trim();
            if (trimmed.StartsWith("#", StringComparison.Ordinal)) trimmed = trimmed.Substring(1);
            global = trimmed.Contains('"');
            // 去除所有引号，再按 . 分段
            return trimmed.Replace("\"", "").Split('.');
        }

        // The builder enforces the rules below, and the input validation asks the same methods for the field it names.
        // The Foundation profile adds narrower rules of its own: it takes "DB.member", but not the "DB".member the builder also reads.
        // The texts are fixed and never contain the caller's value.
        internal const string OneVariable = "one variable name";
        internal const string OneGlobalName = "one quoted global name";
        internal const string OneConstant = "one constant";
        internal const string NotOneGlobalName = "One global name is required here. Put the whole path in one pair of quotes, for example " +
            "\"DB_Line.Ready\", without # before it. Write an expression as op line with one sym, token or lit item for each part, " +
            "and an array element or a quoted local name as SCL source.";
        private const string NotOneVariable = "One variable name is required here, not an expression, array element or constant. " +
            "Write an expression as op line with one sym, token or lit item for each part, assign a constant with literalValue, " +
            "and write anything else as SCL source.";
        private const string BooleanIsNoVariable =
            "TRUE and FALSE are constants, not variable names. Assign them with literalValue, or use a lit item in op line.";
        private const string LiteralNamesVariable = "A constant cannot contain a variable or an expression. " +
            "Write an expression as op line: each variable as a sym item, each operator as a token item and each constant as a lit item.";

        // 局部变量段必须是合法 SCL 标识符；全局（带引号）符号名允许空格/特殊字符，故只校验局部段。
        internal static string? LocalSegmentProblem(string segment)
        {
            var s = segment.Trim();
            bool valid = s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_');
            if (!valid) return NotOneVariable;
            return string.Equals(s, "TRUE", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "FALSE", StringComparison.OrdinalIgnoreCase)
                ? BooleanIsNoVariable : null;
        }

        internal static string? SymbolProblem(string nameSpec)
        {
            var parts = SymbolParts(nameSpec, out bool global);
            return global ? parts.Any(string.IsNullOrWhiteSpace) || !GlobalPath.IsMatch(nameSpec.Trim()) ? NotOneGlobalName : null
                : parts.Select(LocalSegmentProblem).FirstOrDefault(problem => problem != null);
        }

        internal static string? GlobalPathProblem(string path) =>
            path.Split('.').Any(string.IsNullOrWhiteSpace) ? "Every part of the global path needs a name." : null;

        // Quoted parts may hold any text; outside the quotes only dots and plain identifiers are allowed.
        private static readonly Regex GlobalPath = new Regex(
            @"\A(?:""[^""]+""|[\p{L}_][\p{L}\p{Nd}_]*)(?:\.(?:""[^""]+""|[\p{L}_][\p{L}\p{Nd}_]*))*\z", RegexOptions.CultureInvariant);

        // "Limit", #Limit and "Type"#Value alone can be a named constant. TIA exports write it with another scope, but the schema
        // allows this form, so it stays accepted.
        private static readonly Regex NamedConstant = new Regex(
            @"\A(?:#?""[^""]+""|#[\p{L}_][\p{L}\p{Nd}_]*|""[^""]+""#(?:""[^""]+""|[\p{L}_][\p{L}\p{Nd}_]*))\z", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Operators =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NOT", "AND", "OR", "XOR", "MOD" };

        // Otherwise only text that can never belong to a literal counts: a quoted name or #name outside a string.
        // The # of a typed literal (T#5s, 16#FF, P#DB1.DBX0.0) follows its prefix directly. A quote without a partner names nothing.
        internal static string? LiteralProblem(string value)
        {
            if (NamedConstant.IsMatch(value.Trim())) return null;
            bool text = false;
            for (var i = 0; i < value.Length; i++)
            {
                char c = value[i], before = i == 0 ? ' ' : value[i - 1];
                if (text)
                {
                    if (c == '$') i++;
                    else if (c == '\'') text = false;
                }
                else if (c == '\'') text = true;
                else if (c == '"')
                {
                    int close = value.IndexOf('"', i + 1);
                    if (close < 0) continue;
                    if (before != '#') return LiteralNamesVariable;
                    i = close;
                }
                else if (c == '#' && before != '#' && NoTypePrefix(value, i)
                    && i + 1 < value.Length && (char.IsLetter(value[i + 1]) || value[i + 1] == '_'
                        || (value[i + 1] == '"' && value.IndexOf('"', i + 2) >= 0)))
                    return LiteralNamesVariable;
            }
            return null;
        }

        private static bool NoTypePrefix(string value, int end)
        {
            int start = end;
            while (start > 0 && (char.IsLetterOrDigit(value[start - 1]) || value[start - 1] == '_')) start--;
            return start == end || Operators.Contains(value.Substring(start, end - start));
        }

        private static void Refuse(string? problem)
        {
            if (problem != null) throw new ArgumentException(problem);
        }

        public StructuredTextXmlBuilder LiteralConstant(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("An SCL constant must not be empty.", nameof(value));
            Refuse(LiteralProblem(value));

            _xml.Append("<Access Scope=\"LiteralConstant\" UId=\"").Append(Next()).AppendLine("\">");
            _xml.Append("<Constant UId=\"").Append(Next()).AppendLine("\">");
            _xml.Append("<ConstantValue UId=\"").Append(Next()).Append("\">").Append(Escape(value)).AppendLine("</ConstantValue>");
            _xml.AppendLine("</Constant>");
            _xml.AppendLine("</Access>");
            return this;
        }

        public StructuredTextXmlBuilder Assignment(string target, string literalValue, int indent = 0)
        {
            if (indent > 0) Blank(indent);
            // target 通过 Symbol 智能识别 scope（"x" 全局 / x 局部）
            Symbol(target).Blank().Token(":=").Blank().LiteralConstant(literalValue).Token(";").NewLine();
            return this;
        }

        // 符号 -> 符号 赋值，例如 "Q_RunLamp4" := "Q_RunLamp3"。target 与 source 各自走 Symbol 识别。
        public StructuredTextXmlBuilder AssignFromSymbol(string target, string source, int indent = 0)
        {
            if (indent > 0) Blank(indent);
            Symbol(target).Blank().Token(":=").Blank().Symbol(source).Token(";").NewLine();
            return this;
        }

        public StructuredTextXmlBuilder IfHeader(string conditionVariable, int indent = 0)
        {
            if (indent > 0) Blank(indent);
            Token("IF").Blank().Symbol(conditionVariable).Blank().Token("THEN").NewLine();
            return this;
        }

        // ELSIF — 多段优先级常用
        public StructuredTextXmlBuilder ElsIfHeader(string conditionVariable, int indent = 0)
        {
            if (indent > 0) Blank(indent);
            Token("ELSIF").Blank().Symbol(conditionVariable).Blank().Token("THEN").NewLine();
            return this;
        }

        public StructuredTextXmlBuilder ElseLine(int indent = 0)
        {
            if (indent > 0) Blank(indent);
            Token("ELSE").NewLine();
            return this;
        }

        public StructuredTextXmlBuilder EndIf(int indent = 0)
        {
            if (indent > 0) Blank(indent);
            Token("END_IF").Token(";").NewLine();
            return this;
        }

        private static readonly HashSet<string> BranchKeywords =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "THEN", "ELSE", "DO", "OF", "REPEAT" };

        // Ends op line. lastToken is null after a symbol or constant; a semicolon after a branch keyword would be an empty statement.
        internal StructuredTextXmlBuilder EndLine(string? lastToken)
        {
            string last = lastToken?.Trim() ?? "";
            if (last != ";" && !BranchKeywords.Contains(last)) Token(";");
            return NewLine();
        }

        public string BuildInnerXml()
        {
            return _xml.ToString();
        }

        public string BuildStructuredTextXml()
        {
            return "<StructuredText xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4\">" +
                   Environment.NewLine +
                   BuildInnerXml() +
                   "</StructuredText>";
        }

        public static JsonObject RunProbe(string fixtureDirectory, string reportDirectory)
        {
            Directory.CreateDirectory(reportDirectory);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var goldenPath = Path.Combine(fixtureDirectory, "FC_StartStop.xml");
            var generatedPath = Path.Combine(reportDirectory, "StructuredText_StartStop.generated_" + stamp + ".xml");
            var jsonPath = Path.Combine(reportDirectory, "structured_text_builder_probe_" + stamp + ".json");
            var mdPath = Path.Combine(reportDirectory, "structured_text_builder_probe_" + stamp + ".md");

            var generatedXml = new StructuredTextXmlBuilder()
                .IfHeader("EStop")
                .Assignment("Run", "FALSE", indent: 2)
                .ElseLine()
                .IfHeader("Stop", indent: 2)
                .Assignment("Run", "FALSE", indent: 4)
                .EndIf(indent: 2)
                .IfHeader("Start", indent: 2)
                .Assignment("Run", "TRUE", indent: 4)
                .EndIf(indent: 2)
                .Token("END_IF").Token(";")
                .BuildStructuredTextXml();

            File.WriteAllText(generatedPath, generatedXml, Encoding.UTF8);
            var golden = AnalyzeStructuredText(goldenPath);
            var generated = AnalyzeStructuredText(generatedPath);
            var semanticEqual = CompareSemantics(golden, generated);

            var root = new JsonObject
            {
                ["timestamp"] = DateTime.Now.ToString("O"),
                ["mode"] = "offline-structured-text-builder-probe",
                ["goldenPath"] = goldenPath,
                ["generatedPath"] = generatedPath,
                ["safetyPolicy"] = new JsonObject
                {
                    ["tia"] = "离线生成和解析 StructuredText XML，不连接 TIA Portal，不导入 PLC 块。",
                    ["write"] = "只写 reports 目录下的生成样本和探针报告，不修改 TMP_EXPORT 或交付包。"
                },
                ["golden"] = golden,
                ["generated"] = generated,
                ["semanticEqual"] = semanticEqual,
                ["ok"] = golden["ok"]?.GetValue<bool>() == true &&
                       generated["ok"]?.GetValue<bool>() == true &&
                       semanticEqual
            };

            File.WriteAllText(jsonPath, root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }), Encoding.UTF8);
            File.WriteAllText(mdPath, BuildProbeMarkdown(root, jsonPath), Encoding.UTF8);
            root["jsonPath"] = jsonPath;
            root["markdownPath"] = mdPath;
            return root;
        }

        public static JsonObject AnalyzeStructuredText(string path)
        {
            var root = new JsonObject
            {
                ["path"] = path,
                ["exists"] = File.Exists(path)
            };
            if (!File.Exists(path))
            {
                root["ok"] = false;
                root["error"] = "The file does not exist.";
                return root;
            }

            try
            {
                var doc = SafeXml.LoadDocument(path, LoadOptions.PreserveWhitespace);
                var structuredText = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "StructuredText");
                var tokens = doc.Descendants().Where(x => x.Name.LocalName == "Token")
                    .Select(x => x.Attribute("Text")?.Value ?? "")
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToArray();
                var variables = doc.Descendants().Where(x => x.Name.LocalName == "Component")
                    .Select(x => x.Attribute("Name")?.Value ?? "")
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToArray();
                var constants = doc.Descendants().Where(x => x.Name.LocalName == "ConstantValue")
                    .Select(x => x.Value)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToArray();

                root["ok"] = structuredText != null && tokens.Length > 0;
                root["tokens"] = new JsonArray(tokens.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                root["variables"] = new JsonArray(variables.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                root["constants"] = new JsonArray(constants.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                root["assignmentCount"] = tokens.Count(x => x == ":=");
                root["ifCount"] = tokens.Count(x => x == "IF");
                root["endIfCount"] = tokens.Count(x => x == "END_IF");
                return root;
            }
            catch (Exception ex)
            {
                root["ok"] = false;
                root["error"] = ex.Message;
                return root;
            }
        }

        private static bool CompareSemantics(JsonObject golden, JsonObject generated)
        {
            return NormalizeArray(golden, "tokens").SequenceEqual(NormalizeArray(generated, "tokens"), StringComparer.Ordinal) &&
                   NormalizeArray(golden, "variables").SequenceEqual(NormalizeArray(generated, "variables"), StringComparer.Ordinal) &&
                   NormalizeArray(golden, "constants").SequenceEqual(NormalizeArray(generated, "constants"), StringComparer.Ordinal) &&
                   golden["assignmentCount"]?.ToString() == generated["assignmentCount"]?.ToString() &&
                   golden["ifCount"]?.ToString() == generated["ifCount"]?.ToString() &&
                   golden["endIfCount"]?.ToString() == generated["endIfCount"]?.ToString();
        }

        private static string[] NormalizeArray(JsonObject root, string name)
        {
            return (root[name] as JsonArray ?? new JsonArray())
                .Select(x => x?.ToString() ?? "")
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToArray();
        }

        private static string BuildProbeMarkdown(JsonObject root, string jsonPath)
        {
            var md = new StringBuilder();
            md.AppendLine("# StructuredText Builder Probe");
            md.AppendLine();
            md.AppendLine("Generated: " + root["timestamp"]);
            md.AppendLine("JSON: " + jsonPath);
            md.AppendLine();
            md.AppendLine("## Safety");
            md.AppendLine("- 离线生成和解析 StructuredText XML，不连接 TIA Portal，不导入 PLC 块。");
            md.AppendLine("- 只写 reports 目录下的生成样本和探针报告，不修改 TMP_EXPORT 或交付包。");
            md.AppendLine();
            md.AppendLine("## Summary");
            md.AppendLine("- OK: " + root["ok"]);
            md.AppendLine("- Semantic equal to golden: " + root["semanticEqual"]);
            md.AppendLine("- Golden: " + root["goldenPath"]);
            md.AppendLine("- Generated: " + root["generatedPath"]);
            md.AppendLine();
            if (root["generated"] is JsonObject generated)
            {
                md.AppendLine("## Generated Semantics");
                md.AppendLine("- IF count: " + generated["ifCount"]);
                md.AppendLine("- END_IF count: " + generated["endIfCount"]);
                md.AppendLine("- Assignment count: " + generated["assignmentCount"]);
                md.AppendLine("- Variables: " + string.Join(", ", NormalizeArray(generated, "variables")));
                md.AppendLine("- Constants: " + string.Join(", ", NormalizeArray(generated, "constants")));
            }

            return md.ToString();
        }

        private int Next()
        {
            return _uid++;
        }

        private static string Escape(string value)
        {
            return SecurityElement.Escape(value) ?? "";
        }
    }
}
