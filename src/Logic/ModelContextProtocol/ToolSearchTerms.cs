using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TiaMcpServer.ModelContextProtocol
{
    public static class ToolSearchTerms
    {
        private static readonly Lazy<MatchEvaluator> TranslateRun = new Lazy<MatchEvaluator>(LoadTranslator);

        // BMP and supplementary CJK ideographs. A run boundary also separates adjacent English words.
        private static readonly Regex IdeographRuns = new Regex(@"(?:[\u3007\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]|[\uD840-\uD88F][\uDC00-\uDFFF])+");
        private static readonly char[] Separators = {
            ' ', ',', ';', '\t', '\r', '\n',
            '\uFF0C', '\u3001', '\uFF1B', '\u3002', '\uFF01', '\uFF1F', '\uFF08', '\uFF09', '\uFF1A', '\u3000',
        };

        private static MatchEvaluator LoadTranslator()
        {
            const string resource = "TiaMcp.ToolSearchTerms.json";
            using var stream = typeof(ToolSearchTerms).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("Missing embedded resource " + resource);
            var vocabulary = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
                ?? throw new JsonException("Expected a vocabulary object in " + resource);
            var knownTerms = new Regex(string.Join("|", vocabulary.Keys.OrderByDescending(key => key.Length).Select(Regex.Escape)));
            // Longest alternatives win. Spaces around each translation leave unknown runs intact for alias matching.
            return run => " " + knownTerms.Replace(run.Value, term => " " + vocabulary[term.Value] + " ") + " ";
        }

        public readonly struct TermGroup
        {
            public TermGroup(string[] terms, bool chinese)
            {
                Terms = terms;
                Chinese = chinese;
            }

            public string[] Terms { get; }

            public bool Chinese { get; }
        }

        // One group per word the user typed; a Chinese word expands to several English terms inside its group.
        // As in Expand, a query with Chinese words lists each term once.
        public static TermGroup[] ExpandGroups(string? query)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool dedupe = IdeographRuns.IsMatch(query ?? "");
            return (query ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries)
                .Select(word => new TermGroup(Expand(word, out bool chinese).Where(term => !dedupe || seen.Add(term)).ToArray(), chinese))
                .Where(group => group.Terms.Length > 0).ToArray();
        }

        public static string[] Expand(string? query, out bool containsCjk)
        {
            string expanded = query ?? "";
            containsCjk = IdeographRuns.IsMatch(expanded);
            if (containsCjk) expanded = IdeographRuns.Replace(expanded, TranslateRun.Value);
            var terms = expanded.Split(Separators, StringSplitOptions.RemoveEmptyEntries)
                .Select(term => term.Trim().ToLowerInvariant()).Where(term => term.Length > 0);
            return (containsCjk ? terms.Distinct(StringComparer.Ordinal) : terms).ToArray();
        }
    }
}
