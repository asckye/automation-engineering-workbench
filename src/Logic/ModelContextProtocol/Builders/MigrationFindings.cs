using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    internal sealed class MigrationFindings
    {
        internal readonly HashSet<string> Disabled;
        private readonly JsonArray rows = new JsonArray();
        private readonly int limit;
        private int warnings, infos;

        internal MigrationFindings(string rulesJson, int limit)
        {
            var disabled = string.IsNullOrWhiteSpace(rulesJson) ? null : JsonNode.Parse(rulesJson)?["disable"] as JsonArray;
            Disabled = new HashSet<string>(disabled?.Select(value => value!.ToString()) ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            this.limit = limit;
        }

        internal bool Retain(string severity)
        {
            if (severity == "warning") warnings++;
            else infos++;
            return rows.Count < limit;
        }

        internal void Add(JsonObject row) => rows.Add(row);

        internal static string Excerpt(string line) => line.Length > 200 ? line.Substring(0, 200) : line;

        internal string AnalyzeUnifiedJs(string text, JsonObject data)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (var hint in UnifiedScriptHints.Hints(text))
            {
                string id = (string)hint["rule"]!;
                string severity = id == "UJS007" ? "info" : "warning";
                if (Disabled.Contains(id) || !Retain(severity)) continue;
                hint["severity"] = severity;
                hint["text"] = Excerpt(lines[(int)hint["line"]! - 1]);
                Add(hint);
            }
            data["hintOnly"] = true;
            return Complete(data, "unifiedJs", lines.Length, UnifiedScriptHints.RuleCatalog(),
                "Hints only; they never block or change a write. CompileHmiDiagnostics and TIA remain the verdict.");
        }

        internal string Complete(JsonObject data, string language, int lineCount, JsonObject rules, string verdict, bool structureTruncated = false)
        {
            int count = warnings + infos;
            data["language"] = language;
            data["lineCount"] = lineCount;
            data["findingCount"] = count;
            data["errors"] = 0;
            data["warnings"] = warnings;
            data["infos"] = infos;
            data["findings"] = rows;
            data["truncated"] = count > limit || structureTruncated;
            data["disabledRules"] = new JsonArray(Disabled.Select(rule => (JsonNode)rule).ToArray());
            data["rules"] = rules;
            data["ok"] = true;
            data["verdictNote"] = verdict;
            data["apiCallSuccess"] = true;
            data["dataComplete"] = count <= limit && !structureTruncated;
            return count + " finding(s) in " + lineCount + " line(s).";
        }
    }
}
