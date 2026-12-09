using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.Documentation
{
    // One regex time budget shared by every regex applied to one page (or one table of contents title). Each call gets the time that is
    // left; an exhausted budget throws RegexMatchTimeoutException, which the caller reports as a skipped page.
    internal sealed class RegexBudget
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly TimeSpan limit;

        internal RegexBudget(TimeSpan limit) { this.limit = limit; }

        internal TimeSpan Remaining
        {
            get
            {
                var left = limit - clock.Elapsed;
                if (left <= TimeSpan.Zero) throw new RegexMatchTimeoutException("The regex time budget of the page is used up.");
                return left;
            }
        }
    }

    // Tolerant text extraction from help pages. Topic pages are XHTML with a UTF-8 BOM, but they are not parsed as XML: pages may use
    // HTML entities without a DTD or be not well-formed. No DTD or external resource is ever resolved; entities are decoded as text.
    internal static class HelpPageText
    {
        private const RegexOptions Options = RegexOptions.CultureInvariant;
        private const RegexOptions Text = RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private const string Dropped = @"<!--.*?-->|<!\[CDATA\[.*?\]\]>|<\?.*?\?>|<!DOCTYPE[^>]*>|<(head|script|style)\b[^>]*>.*?</\1\s*>";
        private const string Block = @"</?(p|div|br|li|tr|td|th|h[1-6]|table|ul|ol|dt|dd|pre|section|blockquote)\b[^>]*>";
        private const string Tag = @"<[^>]*>";
        private const string Title = @"<title\b[^>]*>(?<t>.*?)</title\s*>";
        private const string MetaContent = @"<meta\b[^>]*?\bcontent\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)')";
        private const string Space = @"[ \t\f\v\u00A0]+";
        private const string Lines = @"\s*\n\s*";

        internal static string Decode(byte[] bytes)
        {
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return new UTF8Encoding(false, false).GetString(bytes, offset, bytes.Length - offset);
        }

        // Body text with paragraph breaks kept as single newlines.
        internal static string Body(string page, RegexBudget budget)
        {
            string text = Regex.Replace(page, Dropped, " ", Text, budget.Remaining);
            text = Regex.Replace(text, Block, "\n", RegexOptions.IgnoreCase | Options, budget.Remaining);
            text = Regex.Replace(text, Tag, " ", Options, budget.Remaining);
            text = WebUtility.HtmlDecode(text).Replace("\r", string.Empty);
            text = Regex.Replace(text, Space, " ", Options, budget.Remaining);
            return Regex.Replace(text, Lines, "\n", Options, budget.Remaining).Trim();
        }

        internal static string PageTitle(string page, RegexBudget budget)
        {
            var match = Regex.Match(page, Title, Text, budget.Remaining);
            return match.Success ? Clean(match.Groups["t"].Value, budget) : string.Empty;
        }

        // Values of the head's <meta content="..."> entries (page id, parent id, Toc id, title ...).
        internal static List<string> MetaValues(string page, RegexBudget budget)
        {
            var values = new List<string>();
            int end = page.IndexOf("</head", StringComparison.OrdinalIgnoreCase);
            string head = end < 0 ? page : page.Substring(0, end);
            for (var match = Regex.Match(head, MetaContent, RegexOptions.IgnoreCase | Options, budget.Remaining); match.Success; match = match.NextMatch())
                values.Add(WebUtility.HtmlDecode(match.Groups["v"].Value).Trim());
            return values;
        }

        internal static string Clean(string text, RegexBudget budget)
        {
            string plain = WebUtility.HtmlDecode(Regex.Replace(text, Tag, " ", Options, budget.Remaining)).Replace('\n', ' ').Replace('\r', ' ');
            return Regex.Replace(plain, Space, " ", Options, budget.Remaining).Trim();
        }
    }
}
