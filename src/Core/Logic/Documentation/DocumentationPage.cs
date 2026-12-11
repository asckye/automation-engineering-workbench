using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Documentation
{
    // One searchable unit: a TIA help topic page or a manual section.
    internal sealed class DocumentationPage
    {
        internal string Source = string.Empty;
        internal string File = string.Empty;
        internal string PageId = string.Empty;
        internal string TocId = string.Empty;
        internal string Title = string.Empty;
        internal IReadOnlyList<string> ChapterPath = Array.Empty<string>();
        internal string Text = string.Empty;
        internal Dictionary<string, int> Terms = new Dictionary<string, int>(StringComparer.Ordinal);
        internal HashSet<string> TitleTerms = new HashSet<string>(StringComparer.Ordinal);
        internal HashSet<string> ChapterTerms = new HashSet<string>(StringComparer.Ordinal);
    }

    public sealed class DocumentationHit
    {
        public string Source { get; internal set; } = string.Empty;
        public string Title { get; internal set; } = string.Empty;
        public IReadOnlyList<string> ChapterPath { get; internal set; } = Array.Empty<string>();
        public string Excerpt { get; internal set; } = string.Empty;
        public string File { get; internal set; } = string.Empty;
        public string PageId { get; internal set; } = string.Empty;
        public double Score { get; internal set; }

        public JsonObject ToJson() => new JsonObject {
            ["source"] = Source, ["title"] = Title, ["chapterPath"] = new JsonArray(ChapterPath.Select(p => (JsonNode)p!).ToArray()),
            ["excerpt"] = Excerpt, ["file"] = File, ["pageId"] = PageId, ["score"] = Score };
    }

    internal static class DocumentationRanking
    {
        // BM25-like weight per matched term, with title and chapter bonuses, scaled by the share of query terms found.
        internal static List<DocumentationHit> Rank(IReadOnlyList<DocumentationPage> pages, IReadOnlyList<string> query, int excerptLength)
        {
            var hits = new List<(DocumentationPage Page, double Score, string Best)>();
            if (pages.Count == 0 || query.Count == 0) return new List<DocumentationHit>();
            var idf = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string term in query)
            {
                int df = 0;
                foreach (var page in pages) if (page.Terms.ContainsKey(term) || page.TitleTerms.Contains(term)) df++;
                idf[term] = Math.Log(1 + (pages.Count - df + 0.5) / (df + 0.5));
            }
            foreach (var page in pages)
            {
                double score = 0, best = -1; int matched = 0; string bestTerm = string.Empty;
                foreach (string term in query)
                {
                    page.Terms.TryGetValue(term, out int tf);
                    bool inTitle = page.TitleTerms.Contains(term), inChapter = page.ChapterTerms.Contains(term);
                    if (tf == 0 && !inTitle && !inChapter) continue;
                    matched++;
                    double weight = idf[term] * (tf / (tf + 1.2) + (inTitle ? 1.5 : 0) + (inChapter ? 0.5 : 0));
                    score += weight;
                    if (tf > 0 && idf[term] > best) { best = idf[term]; bestTerm = term; }
                }
                if (matched == 0) continue;
                double coverage = (double)matched / query.Count;
                hits.Add((page, score * coverage * coverage, bestTerm));
            }
            return hits.Select(h => new DocumentationHit {
                Source = h.Page.Source, Title = h.Page.Title, ChapterPath = h.Page.ChapterPath, File = h.Page.File, PageId = h.Page.PageId,
                Score = Math.Round(h.Score, 3), Excerpt = Excerpt(h.Page.Text, h.Best, excerptLength) }).ToList();
        }

        internal static IEnumerable<DocumentationHit> Order(IEnumerable<DocumentationHit> hits) => hits
            .OrderByDescending(h => h.Score).ThenBy(h => h.Source, StringComparer.Ordinal)
            .ThenBy(h => h.File, StringComparer.Ordinal).ThenBy(h => h.PageId, StringComparer.Ordinal);

        internal static string Excerpt(string text, string term, int length)
        {
            if (length < 8) length = 8;
            string flat = text.Replace('\n', ' ');
            int position = -1, needleLength = 0;
            if (term.Length > 0)
            {
                string needle = HelpTokenizer.IsCode(term) ? term.Substring(3) : term;
                position = flat.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                needleLength = needle.Length;
            }
            if (flat.Length <= length) return flat;
            int start = position < 0 ? 0 : Math.Max(0, position + needleLength / 2 - length / 2);
            int room = length - (start > 0 ? 1 : 0);
            if (start + room >= flat.Length)
            {
                start = Math.Max(0, flat.Length - room);
                return (start > 0 ? "…" : "") + flat.Substring(start);
            }
            return (start > 0 ? "…" : "") + flat.Substring(start, room - 1) + "…";
        }
    }
}
