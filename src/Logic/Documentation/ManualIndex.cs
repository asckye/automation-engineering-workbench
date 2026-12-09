using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaMcp.Logic.Documentation
{
    // User manuals placed under <dataRoot>/manuals/**/*.md|*.txt. Markdown is split into sections at "#" headings; each section's
    // chapter path is its parent headings. A missing or empty folder is silent. PDF is not read. Links and reparse points are skipped;
    // unreadable folders and locked files become warnings. Headings and code fences are parsed by hand (no backtracking).
    public sealed class ManualIndex
    {
        private readonly OfflineDocumentationLimits limits;

        public string Root { get; }

        public ManualIndex(string manualsRoot, OfflineDocumentationLimits? limits = null)
        {
            Root = LocalPathGuard.Absolute(manualsRoot, nameof(manualsRoot));
            this.limits = limits ?? new OfflineDocumentationLimits();
        }

        internal List<DocumentationPage> Load(List<string> warnings)
        {
            var pages = new List<DocumentationPage>();
            try { LocalPathGuard.RequireLocal(Root, nameof(Root)); }
            catch (ArgumentException ex) { warnings.Add("Manuals folder refused: " + ex.Message); return pages; }
            if (!Directory.Exists(Root)) return pages;
            var files = new List<string>();
            Collect(Root, files, warnings);
            files.Sort(StringComparer.OrdinalIgnoreCase);
            if (files.Count > limits.MaximumManualFiles)
            {
                warnings.Add("Only the first " + limits.MaximumManualFiles + " manual files are searched.");
                files.RemoveRange(limits.MaximumManualFiles, files.Count - limits.MaximumManualFiles);
            }
            long total = 0;
            foreach (string file in files)
            {
                string relative = file.Substring(Root.TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace('\\', '/');
                byte[] bytes;
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    long length = stream.Length;
                    if (length > limits.MaximumManualFileBytes)
                    {
                        warnings.Add("Skipped manual " + relative + ": larger than " + limits.MaximumManualFileBytes + " bytes.");
                        continue;
                    }
                    if (total + length > limits.MaximumManualBytes)
                    {
                        warnings.Add("Manuals size cap of " + limits.MaximumManualBytes + " bytes reached at " + relative + ".");
                        break;
                    }
                    bytes = new byte[length];
                    int read = 0, n;
                    while (read < bytes.Length && (n = stream.Read(bytes, read, bytes.Length - read)) > 0) read += n;
                    if (read < bytes.Length) Array.Resize(ref bytes, read);
                    total += length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add("Skipped unreadable manual " + relative + " (" + ex.GetType().Name + ").");
                    continue;
                }
                string text = HelpPageText.Decode(bytes).Replace("\r\n", "\n").Replace('\r', '\n');
                if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) pages.AddRange(Sections(relative, text));
                else pages.Add(Page(relative, "L1", Path.GetFileNameWithoutExtension(file), Array.Empty<string>(), text));
            }
            return pages;
        }

        private static void Collect(string directory, List<string> files, List<string> warnings)
        {
            string[] children;
            try { children = Directory.GetFileSystemEntries(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add("Skipped unreadable manual folder " + Path.GetFileName(directory) + " (" + ex.GetType().Name + ").");
                return;
            }
            foreach (string path in children.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add("Skipped unreadable manual path " + Path.GetFileName(path) + " (" + ex.GetType().Name + ").");
                    continue;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0) { warnings.Add("Skipped linked manual path " + Path.GetFileName(path) + "."); continue; }
                if ((attributes & FileAttributes.Directory) != 0) Collect(path, files, warnings);
                else if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) files.Add(path);
            }
        }

        private IEnumerable<DocumentationPage> Sections(string relative, string text)
        {
            string[] lines = text.Split('\n');
            var headings = new List<(int Level, string Title)>();
            string title = Path.GetFileNameWithoutExtension(relative);
            IReadOnlyList<string> chapter = Array.Empty<string>();
            int start = 1;
            var body = new StringBuilder();
            bool fenced = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (IsFence(line)) fenced = !fenced;
                if (fenced || !TryHeading(line, out int level, out string heading)) { body.Append(line).Append('\n'); continue; }
                if (body.ToString().Trim().Length != 0 || start > 1) yield return Page(relative, "L" + start, title, chapter, body.ToString());
                headings.RemoveAll(h => h.Level >= level);
                chapter = headings.Select(h => h.Title).ToArray();
                title = heading;
                headings.Add((level, title));
                start = i + 1;
                body.Clear();
            }
            if (body.ToString().Trim().Length != 0 || start > 1) yield return Page(relative, "L" + start, title, chapter, body.ToString());
        }

        // ``` or ~~~ after at most three spaces.
        private static bool IsFence(string line)
        {
            int at = 0;
            while (at < line.Length && at < 3 && line[at] == ' ') at++;
            return string.CompareOrdinal(line, at, "```", 0, 3) == 0 || string.CompareOrdinal(line, at, "~~~", 0, 3) == 0;
        }

        // ATX heading: 1-6 '#', then a space or tab, then the title; an optional closing run of '#' is dropped. Linear in the line length.
        internal static bool TryHeading(string line, out int level, out string title)
        {
            level = 0; title = string.Empty;
            while (level < line.Length && line[level] == '#') level++;
            if (level < 1 || level > 6 || level == line.Length || line[level] is not (' ' or '\t')) { level = 0; return false; }
            int end = line.Length;
            while (end > level && line[end - 1] is ' ' or '\t') end--;
            int closing = end;
            while (closing > level && line[closing - 1] == '#') closing--;
            if (closing < end && (closing == level || line[closing - 1] is ' ' or '\t')) end = closing;
            title = line.Substring(level, end - level).Trim();
            return true;
        }

        private DocumentationPage Page(string relative, string id, string title, IReadOnlyList<string> chapter, string text)
        {
            string body = text.Trim();
            return new DocumentationPage {
                Source = "manuals", File = relative, PageId = id, Title = title, ChapterPath = chapter,
                Text = body.Length > limits.MaximumStoredTextCharacters ? body.Substring(0, limits.MaximumStoredTextCharacters) : body,
                Terms = HelpTokenizer.Frequencies(body),
                TitleTerms = new HashSet<string>(HelpTokenizer.Tokenize(title), StringComparer.Ordinal),
                ChapterTerms = new HashSet<string>(HelpTokenizer.Tokenize(string.Join(" ", chapter)), StringComparer.Ordinal) };
        }
    }
}
