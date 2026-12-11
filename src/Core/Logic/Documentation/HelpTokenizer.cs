using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.Documentation
{
    // Search tokens shared by the help index, the manuals index and queries.
    // - Identifiers keep underscores and digits as one token (PID_Compact -> pid_compact, MB_CLIENT -> mb_client); Latin is case-insensitive.
    // - Hexadecimal status codes become one normalised code token: 16#80C4, W#16#80C4, DW#16#000080C4, 0x80C4 and a bare 80C4 all give
    //   "16#80C4" (leading zeros removed, at least 4 digits kept). A bare word is a code only when it is exactly 4 hexadecimal digits with
    //   at least one decimal digit and at least one letter A-F, and is not a block or area name (DB10, FC12, C100, ...); plain decimal
    //   numbers such as 1500 stay ordinary tokens.
    //   The code boundaries use the same character class as the word branch (non-CJK letters, digits, "_"; "#" also before and after a
    //   16# code), so a code written directly next to CJK text (错误代码16#8090表示) is still one code token.
    // - CJK runs give every single character and every overlapping bigram, so one-character and longer queries both match.
    internal static class HelpTokenizer
    {
        private const int MaximumTokenLength = 64;
        // Kana, CJK extension A, CJK unified ideographs, Hangul syllables, CJK compatibility ideographs (regex escapes).
        private const string CjkRanges = @"\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF\uAC00-\uD7AF\uF900-\uFAFF";
        private static readonly Regex Pattern = new Regex(
            @"(?<![\p{L}\p{Nd}_#-[" + CjkRanges + @"]])(?:(?:L?D?W|B)#)?16#(?<code>[0-9A-Fa-f_]{1,20})(?![\p{L}\p{Nd}_#-[" + CjkRanges + @"]])"
            + @"|(?<![\p{L}\p{Nd}_#-[" + CjkRanges + @"]])0[xX](?<code>[0-9A-Fa-f]{1,16})(?![\p{L}\p{Nd}_-[" + CjkRanges + @"]])"
            + @"|(?<word>[\p{L}\p{Nd}_-[" + CjkRanges + @"]]+)"
            + @"|(?<cjk>[" + CjkRanges + @"]+)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex BareCode = new Regex("^(?=[0-9A-Fa-f]*[0-9])(?=[0-9A-Fa-f]*[A-Fa-f])[0-9A-Fa-f]{4}$",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        private static readonly Regex BlockName = new Regex("^(?:DB|FB|FC|OB|SFB|SFC|UDT|T|C|M|I|Q)[0-9]+$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

        internal static List<string> Tokenize(string text)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(text)) return tokens;
            for (var match = Pattern.Match(text); match.Success; match = match.NextMatch())
            {
                if (match.Groups["code"].Success)
                {
                    string hex = match.Groups["code"].Value.Replace("_", string.Empty);
                    if (hex.Length > 0) tokens.Add(Code(hex));
                }
                else if (match.Groups["word"].Success)
                {
                    string word = match.Groups["word"].Value;
                    if (BareCode.IsMatch(word) && !BlockName.IsMatch(word)) tokens.Add(Code(word));
                    else if (word.Length > 1 && word.Length <= MaximumTokenLength) tokens.Add(word.ToLowerInvariant());
                }
                else
                {
                    string run = match.Groups["cjk"].Value;
                    for (int i = 0; i < run.Length; i++)
                    {
                        tokens.Add(run.Substring(i, 1));
                        if (i + 1 < run.Length) tokens.Add(run.Substring(i, 2));
                    }
                }
            }
            return tokens;
        }

        // Distinct tokens in first-seen order.
        internal static List<string> Distinct(string text)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (string token in Tokenize(text)) if (seen.Add(token)) result.Add(token);
            return result;
        }

        internal static Dictionary<string, int> Frequencies(string text)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string token in Tokenize(text)) counts[token] = counts.TryGetValue(token, out int n) ? n + 1 : 1;
            return counts;
        }

        internal static bool IsCode(string token) => token.StartsWith("16#", StringComparison.Ordinal);

        private static string Code(string hex)
        {
            string digits = hex.TrimStart('0').ToUpper(CultureInfo.InvariantCulture);
            return "16#" + (digits.Length < 4 ? digits.PadLeft(4, '0') : digits);
        }
    }
}
