using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Logic.Documentation
{
    public sealed class OfflineHelpBuildResult
    {
        public bool HelpAvailable { get; internal set; }
        public string Reason { get; internal set; } = string.Empty;
        public string Culture { get; internal set; } = string.Empty;
        public bool IndexComplete { get; internal set; }
        public int ZipsTotal { get; internal set; }
        public int ZipsIndexed { get; internal set; }
        public int ZipsRead { get; internal set; }
        public int Pages { get; internal set; }
        public long IndexBytes { get; internal set; }
        // Segment files opened and hit pages read by the last search.
        public int SegmentsOpened { get; internal set; }
        public int PagesLoaded { get; internal set; }
        public IReadOnlyList<string> InstalledCultures { get; internal set; } = Array.Empty<string>();
        public List<string> Warnings { get; } = new List<string>();
    }

    // A refused cache or index location (UNC, network drive, link or reparse point). Only this, or a refused install/help location,
    // disables the help; every other problem skips an entry or a zip with a warning.
    internal sealed class HelpLocationException : Exception
    {
        internal HelpLocationException(string message) : base(message) { }
    }

    // Offline index of the TIA Portal help installed as <installRoot>\Help\<culture>\*.zip (layout verified on V20 and V21).
    // Each topic zip holds <packageId>/<pageId>.htm XHTML pages and a "Toc\Default.xml" table of contents whose nodes carry title,
    // parentid and tocorder; a package's top-level nodes point to a parent in another zip. The index lives in
    // <dataRoot>/cache/help/<release>/<culture>/<install root key>/ as one self-contained segment file per zip (HelpSegmentFile) plus a
    // manifest (zip path + size + last write time, the segment name, and the zip's top-level Toc nodes for chapter paths across zips).
    // Builds index missing zips within a wall-time budget per call and resume on the next call; searches stream the segments
    // one at a time. Read-only towards the installation; no background thread, no cache, no network. Every zip is read under hard caps
    // (zip size, entry count, bytes actually decompressed per entry and per zip, compression ratio of the bytes actually read, pages,
    // index size, regex time per page).
    public sealed class OfflineHelpIndex
    {
        public const int FormatVersion = 3;
        public const string LayoutNotRecognised = "help layout not recognised";
        public const string InstallationNotFound = "TIA Portal installation not found";
        internal const string ManifestName = "manifest.json";
        private const int MaximumWarnings = 50;
        internal static readonly Regex CulturePattern = new Regex("^[a-z]{2,3}-[A-Z]{2}$", RegexOptions.CultureInvariant);
        private static readonly ConcurrentDictionary<string, object> BuildGates = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly string? installRoot;
        private readonly OfflineDocumentationLimits limits;

        public string ReleaseKey { get; }
        public string Culture { get; }
        public string CacheDirectory { get; }

        public OfflineHelpIndex(string? installRoot, string releaseKey, string culture, string dataRoot, OfflineDocumentationLimits? limits = null)
        {
            if (culture == null || !CulturePattern.IsMatch(culture)) throw new ArgumentException("Use a culture such as en-US or zh-CN.", nameof(culture));
            ReleaseKey = TiaMcp.Versioning.TiaVersionCatalog.Get(releaseKey).Key;
            Culture = culture;
            this.installRoot = installRoot;
            this.limits = limits ?? new OfflineDocumentationLimits();
            string data = LocalPathGuard.RequireLocal(dataRoot, nameof(dataRoot));
            CacheDirectory = Path.Combine(data, "cache", "help", ReleaseKey, Culture, RootKey(installRoot));
        }

        // Culture folders under <installRoot>\Help that hold at least one zip; empty when the layout is not the verified one.
        // Linked (reparse point) culture folders are not listed.
        public static IReadOnlyList<string> InstalledCultures(string installRoot)
        {
            string help = Path.Combine(LocalPathGuard.RequireLocal(installRoot, nameof(installRoot)), "Help");
            if (!Directory.Exists(help)) return Array.Empty<string>();
            var cultures = new List<string>();
            foreach (var folder in new DirectoryInfo(help).EnumerateDirectories())
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 || !CulturePattern.IsMatch(folder.Name)) continue;
                if (folder.EnumerateFiles("*.zip").Any()) cultures.Add(folder.Name);
            }
            cultures.Sort(StringComparer.Ordinal);
            return cultures;
        }

        public OfflineHelpBuildResult Build(CancellationToken cancellation = default)
        {
            var result = new OfflineHelpBuildResult { Culture = Culture };
            string? directory = HelpDirectory(result);
            if (directory == null) return result;
            result.HelpAvailable = true;
            lock (BuildGates.GetOrAdd(CacheDirectory, _ => new object()))
            {
                try
                {
                    var zips = Zips(directory, result);
                    result.ZipsTotal = zips.Count;
                    Guard(CacheDirectory);
                    Directory.CreateDirectory(CacheDirectory);
                    Guard(CacheDirectory);
                    using var processLock = TryLock(result);
                    bool owner = processLock != null, saved = true, capReached = false;
                    var entries = LoadManifest(directory, result, owner);
                    entries.RemoveAll(e => !zips.Any(z => Same(e, z)) || !SegmentPresent(e));
                    if (owner)
                    {
                        DeleteUnreferenced(entries);
                        try { capReached = Extend(directory, entries, zips, result, cancellation); }
                        finally { saved = SaveManifest(directory, entries, result); }
                    }
                    result.ZipsIndexed = entries.Count;
                    result.Pages = entries.Sum(e => e.Pages);
                    result.IndexBytes = entries.Sum(e => e.Bytes);
                    result.IndexComplete = owner && saved && !capReached && entries.Count == zips.Count;
                    foreach (var entry in entries) result.Warnings.AddRange(entry.Skipped);
                }
                catch (HelpLocationException ex)
                {
                    result.HelpAvailable = false;
                    result.IndexComplete = false;
                    result.Reason = "Help index location refused: " + ex.Message;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
                {
                    result.IndexComplete = false;
                    result.Warnings.Add("The help index could not be updated now (" + ex.GetType().Name + "): " + ex.Message);
                }
            }
            if (result.Warnings.Count > MaximumWarnings)
            {
                int more = result.Warnings.Count - MaximumWarnings;
                result.Warnings.RemoveRange(MaximumWarnings, more);
                result.Warnings.Add("… and " + more + " more help index warnings.");
            }
            return result;
        }

        // Cross-process guard for the cache folder; null when another process holds it (that call then only reads the index).
        private FileStream? TryLock(OfflineHelpBuildResult result)
        {
            try { return new FileStream(Path.Combine(CacheDirectory, "build.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex)
            {
                result.Warnings.Add("The help index is in use by another process; partial results are returned (" + ex.GetType().Name + ").");
                return null;
            }
        }

        // Ranked hits. Each segment is opened once to read the postings of the query terms (binary search in its term table); pages are
        // then scored with document frequencies over all segments, and only the top `limit` pages are read for title, text and chapter
        // path. A damaged segment is deleted, its zip is reindexed on a later call, and a warning is returned; an unreadable segment is
        // skipped with a warning. A search opens every segment once (about 2,000 small files on a full V21 install); that cost is
        // accepted in exchange for a small, stateless index.
        internal List<DocumentationHit> Search(IReadOnlyList<string> terms, int limit, int excerptLength, OfflineHelpBuildResult result,
            CancellationToken cancellation = default)
        {
            var hits = new List<DocumentationHit>();
            if (!result.HelpAvailable || terms.Count == 0) return hits;
            string? directory = HelpDirectory(new OfflineHelpBuildResult());
            if (directory == null) return hits;
            lock (BuildGates.GetOrAdd(CacheDirectory, _ => new object()))
            {
                try
                {
                    if (!Directory.Exists(CacheDirectory)) return hits;
                    using var processLock = TryLock(new OfflineHelpBuildResult());
                    var entries = LoadManifest(directory, new OfflineHelpBuildResult(), processLock != null)
                        .Where(e => e.Segment.Length != 0 && SegmentPresent(e)).ToList();
                    var found = terms.Select(_ => new List<(int Entry, Posting Posting)>()).ToList();
                    var failed = new Failures();
                    for (int e = 0; e < entries.Count; e++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        result.SegmentsOpened++;
                        int current = e;
                        Segment(entries[e], failed, result, segment => {
                            for (int t = 0; t < terms.Count; t++)
                                if (segment.Find(terms[t]) is { } range)
                                    foreach (var posting in segment.Postings(range.Start, range.Count)) found[t].Add((current, posting));
                        });
                    }
                    var skip = new HashSet<int>(failed.All.Select(d => entries.IndexOf(d)));
                    int total = entries.Where((_, i) => !skip.Contains(i)).Sum(e => e.Pages);
                    var nodes = new Nodes(this, entries, failed, result);
                    foreach (var (entry, page, score, best) in Rank(terms, found, total, skip, limit))
                        Segment(entries[entry], failed, result, segment => {
                            var hit = segment.ReadPage(page);
                            result.PagesLoaded++;
                            hits.Add(new DocumentationHit {
                                Source = "tiaHelp", Title = hit.Title, ChapterPath = nodes.Chapter(hit.TocId, segment), File = entries[entry].Name,
                                PageId = hit.PageId, Score = Math.Round(score, 3), Excerpt = DocumentationRanking.Excerpt(hit.Text, best, excerptLength) });
                        });
                    if (failed.All.Count != 0) result.IndexComplete = false;
                    if (failed.Damaged.Count != 0) Drop(directory, failed.Damaged, processLock != null, result);
                }
                catch (HelpLocationException ex) { Unreadable(ex); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Unreadable(ex); }
            }
            return hits;

            void Unreadable(Exception ex)
            {
                result.IndexComplete = false;
                result.Warnings.Add("The help index could not be read now (" + ex.GetType().Name + "): " + ex.Message);
            }
        }

        private sealed class Failures
        {
            internal List<ManifestEntry> All { get; } = new List<ManifestEntry>();
            internal List<ManifestEntry> Damaged { get; } = new List<ManifestEntry>();
        }

        // Opens one segment for an action. A damaged segment is recorded for removal, an unreadable one (locked, denied) only skipped;
        // either is skipped for the rest of the search with one warning.
        private void Segment(ManifestEntry entry, Failures failed, OfflineHelpBuildResult result, Action<HelpSegmentFile> action)
        {
            if (failed.All.Contains(entry)) return;
            try
            {
                using var segment = HelpSegmentFile.Open(Path.Combine(CacheDirectory, entry.Segment));
                action(segment);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException or FileNotFoundException)
            {
                failed.All.Add(entry);
                failed.Damaged.Add(entry);
                result.Warnings.Add("Index segment for " + entry.Name + " was damaged and is rebuilt on the next search (" + ex.Message + ")");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.All.Add(entry);
                result.Warnings.Add("Index segment for " + entry.Name + " could not be read now and was skipped (" + ex.GetType().Name + ").");
            }
        }

        // Removes damaged segments and their manifest entries (only with the cache lock); the zips are indexed again by the next build.
        private void Drop(string directory, List<ManifestEntry> damaged, bool owner, OfflineHelpBuildResult result)
        {
            result.IndexComplete = false;
            if (!owner) return;
            var entries = LoadManifest(directory, result, true);
            entries.RemoveAll(m => damaged.Any(d => d.Segment == m.Segment));
            foreach (var entry in damaged) TryDelete(Path.Combine(CacheDirectory, entry.Segment));
            SaveManifest(directory, entries, result);
        }

        // BM25-like scores (idf from the document frequency over all segments, saturated term frequency, title bonus, squared share of
        // query terms found); the best `limit` pages, each with the highest-idf term it contains for its excerpt.
        private static List<(int Entry, int Page, double Score, string Best)> Rank(IReadOnlyList<string> terms,
            List<List<(int Entry, Posting Posting)>> found, int total, ISet<int> skip, int limit)
        {
            var pages = new Dictionary<long, (double Score, int Matched, double BestIdf, string? Best)>();
            for (int t = 0; t < terms.Count; t++)
            {
                var live = found[t].Where(f => !skip.Contains(f.Entry)).ToList();
                double idf = Math.Log(1 + (total - live.Count + 0.5) / (live.Count + 0.5));
                foreach (var (entry, posting) in live)
                {
                    long key = ((long)entry << 32) | (uint)posting.Page;
                    pages.TryGetValue(key, out var page);
                    page.Score += idf * (posting.Frequency / (posting.Frequency + 1.2) + (posting.InTitle ? 1.5 : 0));
                    page.Matched++;
                    if (page.Best == null || posting.Frequency > 0 && idf > page.BestIdf)
                    {
                        page.BestIdf = posting.Frequency > 0 ? idf : -1;
                        page.Best = terms[t];
                    }
                    pages[key] = page;
                }
            }
            return pages.Select(p => (Entry: (int)(p.Key >> 32), Page: (int)(p.Key & 0xFFFFFFFF),
                    Score: p.Value.Score * Math.Pow((double)p.Value.Matched / terms.Count, 2), Best: p.Value.Best ?? string.Empty))
                .OrderByDescending(p => p.Score).ThenBy(p => p.Entry).ThenBy(p => p.Page).Take(limit).ToList();
        }

        // Toc node lookup for chapter paths during one search: the hit's segment, then the manifest's top-level nodes, then the other
        // live segments by binary search (the segment of the last remote find first), memoised per id. At most `limit` hits × 32 levels.
        private sealed class Nodes
        {
            private readonly OfflineHelpIndex index;
            private readonly List<ManifestEntry> entries;
            private readonly Failures failed;
            private readonly OfflineHelpBuildResult result;
            private readonly Dictionary<string, TocNode> tops = new Dictionary<string, TocNode>(StringComparer.Ordinal);
            private readonly Dictionary<string, TocNode?> remote = new Dictionary<string, TocNode?>(StringComparer.Ordinal);
            private int last;

            internal Nodes(OfflineHelpIndex index, List<ManifestEntry> entries, Failures failed, OfflineHelpBuildResult result)
            {
                this.index = index; this.entries = entries; this.failed = failed; this.result = result;
                foreach (var node in entries.SelectMany(e => e.Tops)) if (!tops.ContainsKey(node.Id)) tops.Add(node.Id, node);
            }

            // Ancestor titles of a Toc node, outermost first.
            internal IReadOnlyList<string> Chapter(string tocId, HelpSegmentFile segment)
            {
                var path = new List<string>();
                if (tocId.Length == 0) return path;
                var seen = new HashSet<string>(StringComparer.Ordinal) { tocId };
                string parent = Find(tocId, segment)?.ParentId ?? string.Empty;
                while (path.Count < 32 && parent.Length != 0 && seen.Add(parent) && Find(parent, segment) is { } up)
                {
                    if (up.Title.Length != 0) path.Insert(0, up.Title);
                    parent = up.ParentId;
                }
                return path;
            }

            private TocNode? Find(string id, HelpSegmentFile segment)
            {
                if (segment.FindNode(id) is { } local) return local;
                if (tops.TryGetValue(id, out var top)) return top;
                if (remote.TryGetValue(id, out var known)) return known;
                TocNode? node = null;
                foreach (int i in new[] { last }.Concat(Enumerable.Range(0, entries.Count)).Where(i => i < entries.Count).Distinct())
                {
                    index.Segment(entries[i], failed, result, other => node = other.FindNode(id));
                    if (node != null) { last = i; break; }
                }
                remote[id] = node;
                return node;
            }
        }

        private string? HelpDirectory(OfflineHelpBuildResult result)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) { result.Reason = InstallationNotFound; return null; }
            string install, help, culture;
            try
            {
                install = LocalPathGuard.RequireLocal(installRoot!, nameof(installRoot));
                help = Path.Combine(install, "Help");
                culture = Path.Combine(help, Culture);
                LocalPathGuard.Safe(culture);
                if (!Directory.Exists(help)) { result.Reason = LayoutNotRecognised; return null; }
                if (Directory.Exists(culture) && Directory.EnumerateFiles(culture, "*.zip").Any()) return culture;
                result.InstalledCultures = InstalledCultures(install);
            }
            catch (ArgumentException ex) { result.Reason = "Help location refused: " + ex.Message; return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Reason = "Help location unreadable: " + ex.Message;
                return null;
            }
            result.Reason = result.InstalledCultures.Count == 0 ? LayoutNotRecognised
                : "help culture " + Culture + " not installed; installed: " + string.Join(", ", result.InstalledCultures);
            return null;
        }

        private static void Guard(string path)
        {
            try { LocalPathGuard.Safe(path); }
            catch (ArgumentException ex) { throw new HelpLocationException(ex.Message); }
        }

        private List<ZipFile> Zips(string directory, OfflineHelpBuildResult result)
        {
            var zips = new List<ZipFile>();
            foreach (string path in Directory.EnumerateFiles(directory, "*.zip", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { result.Warnings.Add("Skipped linked help file " + info.Name + "."); continue; }
                if (zips.Count == limits.MaximumZips)
                {
                    result.Warnings.Add("Only the first " + limits.MaximumZips + " help zips are indexed.");
                    break;
                }
                zips.Add(new ZipFile(info.FullName, info.Name, info.Length, info.LastWriteTimeUtc.Ticks));
            }
            return zips;
        }

        private bool SegmentPresent(ManifestEntry entry)
        {
            if (entry.Segment.Length == 0) return true;
            var file = new FileInfo(Path.Combine(CacheDirectory, entry.Segment));
            return file.Exists && file.Length == entry.Bytes;
        }

        private void DeleteUnreferenced(List<ManifestEntry> entries)
        {
            var referenced = new HashSet<string>(entries.Select(e => e.Segment), StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(CacheDirectory).ToArray())
            {
                string name = Path.GetFileName(file);
                if ((name.EndsWith(".seg", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.Ordinal)) && !referenced.Contains(name))
                    TryDelete(file);
            }
        }

        // Indexes missing zips in name order; returns true when a cap was reached. The budget is wall time for the whole call (zip reads,
        // Toc reads, page indexing, segment writes); the caller saves the manifest once at the end.
        private bool Extend(string directory, List<ManifestEntry> entries, List<ZipFile> zips, OfflineHelpBuildResult result,
            CancellationToken cancellation)
        {
            var now = limits.StartClock();
            bool started = false;
            int pages = entries.Sum(e => e.Pages);
            long bytes = entries.Sum(e => e.Bytes);
            foreach (var zip in zips)
            {
                if (entries.Any(e => Same(e, zip))) continue;
                // A cancelled call stops between zips; the zips indexed so far are kept by the manifest save in Build.
                cancellation.ThrowIfCancellationRequested();
                if (now() >= limits.BuildBudget) return false;
                if (pages >= limits.MaximumPages) { result.Warnings.Add("Help index page cap " + limits.MaximumPages + " reached."); return true; }
                if (bytes >= limits.MaximumIndexBytes)
                {
                    result.Warnings.Add("Help index size cap of " + limits.MaximumIndexBytes + " bytes reached.");
                    return true;
                }
                var entry = new ManifestEntry { Path = zip.Path, Name = zip.Name, Size = zip.Size, Modified = zip.Modified };
                var outcome = IndexZip(zip, entry, limits.MaximumPages - pages, limits.MaximumIndexBytes - bytes, now, !started, result);
                if (outcome == ZipOutcome.Retry) continue;
                started = true;
                entries.Add(entry);
                pages += entry.Pages; bytes += entry.Bytes;
                if (outcome == ZipOutcome.CapReached) return true;
            }
            return false;
        }

        // Indexes one zip. Retry = not recorded: the zip is locked or denied, its segment could not be written, or the call's wall budget
        // ran out in a zip that did not start the call (locked attempts before it do not count). A zip that started the call and alone
        // uses the whole budget is recorded as too large.
        private ZipOutcome IndexZip(ZipFile zip, ManifestEntry entry, int pageRoom, long byteRoom, Func<TimeSpan> now, bool startsCall,
            OfflineHelpBuildResult result)
        {
            string tooLarge = "Skipped help zip " + zip.Name + ": larger than " + limits.MaximumZipBytes + " bytes.";
            if (zip.Size > limits.MaximumZipBytes) { entry.Skipped.Add(tooLarge); return ZipOutcome.Done; }
            byte[] bytes;
            try
            {
                using var stream = new FileStream(zip.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                result.ZipsRead++;
                bytes = ReadBounded(stream, limits.MaximumZipBytes);
                limits.AfterZipRead?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Warnings.Add("Help zip " + zip.Name + " could not be read now and is retried on a later search (" + ex.GetType().Name + ").");
                return ZipOutcome.Retry;
            }
            if (bytes.Length > limits.MaximumZipBytes) { entry.Skipped.Add(tooLarge); return ZipOutcome.Done; }
            var pages = new List<DocumentationPage>();
            var nodes = new List<(TocNode Node, List<string> Values)>();
            var outcome = ZipOutcome.Done;
            var budget = new ZipBudget { Remaining = limits.MaximumZipDecompressedBytes };
            try
            {
                using var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
                if (archive.Entries.Count > limits.MaximumEntriesPerZip)
                {
                    entry.Skipped.Add("Skipped help zip " + zip.Name + ": more than " + limits.MaximumEntriesPerZip + " entries.");
                    return ZipOutcome.Done;
                }
                foreach (var item in archive.Entries.Where(IsToc))
                {
                    byte[]? content = ReadEntry(item, zip.Name, entry, budget);
                    if (content != null) nodes.AddRange(ReadToc(content, zip.Name, entry));
                }
                var byId = new Dictionary<string, TocNode>(StringComparer.Ordinal);
                foreach (var (node, _) in nodes) if (node.Id.Length != 0 && !byId.ContainsKey(node.Id)) byId.Add(node.Id, node);
                long segmentBytes = nodes.Sum(n => Size(n.Node.Id) + Size(n.Node.ParentId) + Size(n.Node.Title));
                foreach (var item in archive.Entries.Where(IsPage).OrderBy(PageId, StringComparer.Ordinal))
                {
                    if (now() >= limits.BuildBudget)
                    {
                        if (!startsCall) return ZipOutcome.Retry;
                        entry.Skipped.Clear();
                        entry.Skipped.Add("Skipped help zip " + zip.Name + ": too large to index within the time budget of "
                            + limits.BuildBudget.TotalSeconds + " s.");
                        return ZipOutcome.Done;
                    }
                    if (budget.Exhausted)
                    {
                        entry.Skipped.Add("Skipped the rest of help zip " + zip.Name + ": more than " + limits.MaximumZipDecompressedBytes
                            + " bytes decompressed.");
                        break;
                    }
                    if (pages.Count >= pageRoom)
                    {
                        entry.Skipped.Add("Help index page cap " + limits.MaximumPages + " reached in " + zip.Name + ".");
                        outcome = ZipOutcome.CapReached;
                        break;
                    }
                    try
                    {
                        byte[]? content = ReadEntry(item, zip.Name, entry, budget);
                        if (content == null) continue;
                        var page = MakePage(PageId(item), HelpPageText.Decode(content), byId, nodes);
                        long size = Size(page);
                        if (segmentBytes + size > byteRoom)
                        {
                            entry.Skipped.Add("Help index size cap of " + limits.MaximumIndexBytes + " bytes reached in " + zip.Name + ".");
                            outcome = ZipOutcome.CapReached;
                            break;
                        }
                        pages.Add(page);
                        segmentBytes += size;
                    }
                    catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException)
                    {
                        entry.Skipped.Add("Skipped help page " + zip.Name + "/" + item.FullName + ": " + ex.GetType().Name + ".");
                    }
                    finally
                    {
                        limits.AfterPage?.Invoke();
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException)
            {
                entry.Skipped.Add("Skipped help zip " + zip.Name + ": " + ex.Message);
                return ZipOutcome.Done;
            }
            if (pages.Count == 0 && nodes.Count == 0) return outcome;
            var ids = new HashSet<string>(nodes.Select(n => n.Node.Id), StringComparer.Ordinal);
            entry.Tops.AddRange(nodes.Select(n => n.Node).Where(n => n.Id.Length != 0 && !ids.Contains(n.ParentId)));
            string name = SegmentName(zip.Path), path = Path.Combine(CacheDirectory, name), temp = path + ".tmp";
            try
            {
                Guard(path);
                entry.Bytes = HelpSegmentFile.Write(temp, pages, nodes.Select(n => n.Node).ToList());
                File.Move(temp, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                result.Warnings.Add("Help index segment for " + zip.Name + " could not be written now and is retried later (" + ex.GetType().Name + ").");
                return ZipOutcome.Retry;
            }
            entry.Segment = name;
            entry.Pages = pages.Count;
            return outcome;
        }

        private DocumentationPage MakePage(string fileId, string html, Dictionary<string, TocNode> byId, List<(TocNode Node, List<string> Values)> nodes)
        {
            var regex = new RegexBudget(limits.PageRegexBudget);
            var node = Match(fileId, html, byId, nodes, regex);
            string body = HelpPageText.Body(html, regex);
            string title = node?.Title ?? string.Empty;
            if (title.Length == 0) title = HelpPageText.PageTitle(html, regex);
            if (title.Length == 0) title = fileId;
            return new DocumentationPage {
                Source = "tiaHelp", PageId = fileId, TocId = node?.Id ?? string.Empty, Title = title,
                Text = body.Length > limits.MaximumStoredTextCharacters ? body.Substring(0, limits.MaximumStoredTextCharacters) : body,
                Terms = HelpTokenizer.Frequencies(body),
                TitleTerms = new HashSet<string>(HelpTokenizer.Tokenize(title), StringComparer.Ordinal) };
        }

        private static bool IsToc(ZipArchiveEntry item) =>
            item.FullName.Equals("Toc\\Default.xml", StringComparison.OrdinalIgnoreCase) || item.FullName
                .Equals("Toc/Default.xml", StringComparison.OrdinalIgnoreCase);

        private static bool IsPage(ZipArchiveEntry item) =>
            item.FullName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || item.FullName.EndsWith(".html", StringComparison.OrdinalIgnoreCase);

        // Page id from the entry name without Path APIs (entry names may hold characters that are invalid in paths).
        private static string PageId(ZipArchiveEntry item)
        {
            string name = item.FullName;
            name = name.Substring(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1);
            int dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        // Reads one entry while counting the bytes actually decompressed: the declared sizes are checked first, then the read stops as
        // soon as the real output passes the entry cap, the compression ratio of the declared compressed size, or the zip's remaining
        // decompression budget. A header that understates the size therefore gains nothing.
        private byte[]? ReadEntry(ZipArchiveEntry item, string zipName, ManifestEntry entry, ZipBudget budget)
        {
            string label = "Skipped entry " + zipName + "/" + item.FullName;
            long ratioLimit = (long)limits.MaximumCompressionRatio * item.CompressedLength;
            if (item.Length > limits.MaximumEntryBytes) { entry.Skipped.Add(label + ": larger than " + limits.MaximumEntryBytes + " bytes."); return null; }
            if (item.Length > ratioLimit) { entry.Skipped.Add(label + ": compression ratio above " + limits.MaximumCompressionRatio + "."); return null; }
            try
            {
                using var stream = item.Open();
                byte[]? content = ReadCounted(stream, limits.MaximumEntryBytes, ratioLimit, budget, out long actual);
                if (content != null) return content;
                entry.Skipped.Add(label + (actual > limits.MaximumEntryBytes ? ": larger than " + limits.MaximumEntryBytes + " bytes."
                    : actual > ratioLimit ? ": compression ratio above " + limits.MaximumCompressionRatio + " (actual bytes)."
                    : ": zip decompression budget of " + limits.MaximumZipDecompressedBytes + " bytes exceeded."));
                return null;
            }
            catch (InvalidDataException ex) { entry.Skipped.Add(label + ": " + ex.Message); return null; }
        }

        // Copies a decompressing stream while counting the bytes it really produces; null (and the count so far) once the count passes
        // the entry cap, the ratio limit or the zip's remaining budget. An exhausted budget is marked so the zip stops.
        internal static byte[]? ReadCounted(Stream stream, long entryCap, long ratioLimit, ZipBudget budget, out long actual)
        {
            long allowed = Math.Min(Math.Min(entryCap, ratioLimit), budget.Remaining);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            actual = 0;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                actual += read;
                budget.Remaining -= read;
                if (actual > allowed)
                {
                    if (budget.Remaining <= 0) budget.Remaining = -1;
                    return null;
                }
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }

        private List<(TocNode Node, List<string> Values)> ReadToc(byte[] content, string zipName, ManifestEntry entry)
        {
            var nodes = new List<(TocNode, List<string>)>();
            try
            {
                XDocument document;
                using (var reader = SafeXml.Open(new MemoryStream(content, false), limits.MaximumEntryBytes)) document = XDocument.Load(reader);
                foreach (var element in document.Descendants())
                {
                    var title = element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals("title", StringComparison.OrdinalIgnoreCase));
                    if (title == null) continue;
                    string Attribute(string name) => element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                        ?.Value.Trim() ?? string.Empty;
                    string text;
                    try { text = HelpPageText.Clean(title.Value, new RegexBudget(limits.PageRegexBudget)); }
                    catch (RegexMatchTimeoutException ex)
                    {
                        entry.Skipped.Add("Skipped a table of contents title in " + zipName + " (" + ex.GetType().Name + ").");
                        text = string.Empty;
                    }
                    nodes.Add((new TocNode { Id = Attribute("id"), ParentId = Attribute("parentid"), Title = text },
                        element.Attributes().Select(a => a.Value).ToList()));
                }
            }
            catch (XmlException ex) { entry.Skipped.Add("Skipped table of contents in " + zipName + ": " + ex.Message); }
            return nodes;
        }

        // Toc node of a page: node id equal to the page id, else a node id named in the page's <meta content>, else a node attribute
        // that contains the page id as a whole number. (The VM sample masked the node id format; all three are tolerated.)
        private static TocNode? Match(string fileId, string html, Dictionary<string, TocNode> byId, List<(TocNode Node, List<string> Values)> nodes,
            RegexBudget regex)
        {
            if (byId.TryGetValue(fileId, out var direct)) return direct;
            foreach (string value in HelpPageText.MetaValues(html, regex)) if (byId.TryGetValue(value, out var fromMeta)) return fromMeta;
            foreach (var (node, values) in nodes) if (values.Any(v => ContainsId(v, fileId))) return node;
            return null;
        }

        private static bool ContainsId(string value, string id)
        {
            for (int at = value.IndexOf(id, StringComparison.Ordinal); at >= 0; at = value.IndexOf(id, at + 1, StringComparison.Ordinal))
            {
                bool before = at == 0 || !char.IsLetterOrDigit(value[at - 1]);
                bool after = at + id.Length == value.Length || !char.IsLetterOrDigit(value[at + id.Length]);
                if (before && after) return true;
            }
            return false;
        }

        private static byte[] ReadBounded(Stream stream, long maximum)
        {
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > maximum) break;
            }
            return memory.ToArray();
        }

        private static long Size(string text) => Encoding.UTF8.GetByteCount(text) + 5;

        // Approximate bytes the page takes in a segment file (strings, postings, index records).
        private static long Size(DocumentationPage page) => Size(page.PageId) + Size(page.TocId) + Size(page.Title) + Size(page.Text) + 12
            + page.TitleTerms.Sum(t => Size(t) + 29) + page.Terms.Keys.Sum(t => Size(t) + 29);

        private static bool Same(ManifestEntry entry, ZipFile zip) =>
            entry.Path.Equals(zip.Path, StringComparison.OrdinalIgnoreCase) && entry.Size == zip.Size && entry.Modified == zip.Modified;

        private static string Hash(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", string.Empty).ToLowerInvariant();
        }

        // Unique per write, so a reindexed zip never reuses the name of its damaged or older segment.
        private static string SegmentName(string zipPath) =>
            Hash(zipPath.ToUpperInvariant()).Substring(0, 16) + "-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".seg";

        // Separate cache folders per install root (full path, case and trailing separators normalised). The folders are not bounded:
        // folders of install roots no longer used stay until the user removes them (accepted; each holds only that root's index).
        // Likewise accepted: a search opens every segment of its folder once (about 2,000 small files for a full V21 culture).
        internal static string RootKey(string? installRoot)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) return "none";
            string root = installRoot!.Trim();
            try { root = Path.GetFullPath(root); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            { /* swallow(parse-fallback): an unusable path is refused later by the location guard; the raw text still gives a stable key. */ }
            return Hash(root.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant()).Substring(0, 12);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { /* swallow(cleanup): a leftover temporary or unreferenced segment is deleted again on a later build. */ }
        }

        // ---- manifest ----

        // Reads the manifest; a corrupt, foreign or older-format manifest empties the cache (only when this call owns the cache lock).
        private List<ManifestEntry> LoadManifest(string helpDirectory, OfflineHelpBuildResult result, bool owner)
        {
            string path = Path.Combine(CacheDirectory, ManifestName);
            if (!File.Exists(path)) return new List<ManifestEntry>();
            Guard(path);
            try
            {
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) text = reader.ReadToEnd();
                var root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("Manifest is not an object.");
                if (Value<int>(root, "format") != FormatVersion || Value<string>(root, "release") != ReleaseKey || Value<string>(root, "culture") != Culture
                    || !string.Equals(Value<string>(root, "helpDirectory"), helpDirectory, StringComparison.OrdinalIgnoreCase))
                    return Reset("The help index format or location changed and is rebuilt.");
                var entries = new List<ManifestEntry>();
                foreach (var node in Node(root, "zips").AsArray())
                {
                    var item = node as JsonObject ?? throw new InvalidDataException("Manifest entry is not an object.");
                    var entry = new ManifestEntry {
                        Path = Value<string>(item, "path"), Name = Value<string>(item, "name"), Size = Value<long>(item, "size"),
                        Modified = Value<long>(item, "modified"), Segment = Value<string>(item, "segment"),
                        Pages = Value<int>(item, "pages"), Bytes = Value<long>(item, "bytes") };
                    if (entry.Segment.Length != 0
                            && (entry.Segment.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || !entry.Segment.EndsWith(".seg", StringComparison.Ordinal)))
                        throw new InvalidDataException("Bad segment name.");
                    foreach (var skipped in Node(item, "skipped").AsArray()) entry.Skipped.Add(skipped?.GetValue<string>() ?? string.Empty);
                    foreach (var top in Node(item, "tops").AsArray())
                    {
                        if (top is not JsonArray parts || parts.Count != 3) throw new InvalidDataException("Bad top-level node.");
                        string Part(int i) => parts[i]?.GetValue<string>() ?? throw new InvalidDataException("Bad top-level node.");
                        entry.Tops.Add(new TocNode { Id = Part(0), ParentId = Part(1), Title = Part(2) });
                    }
                    entries.Add(entry);
                }
                return entries;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or InvalidDataException)
            {
                return Reset("The help index was corrupt and is rebuilt (" + ex.GetType().Name + ").");
            }

            static JsonNode Node(JsonObject parent, string name) => parent[name] ?? throw new InvalidDataException("Missing " + name + ".");
            static T Value<T>(JsonObject parent, string name) => Node(parent, name).GetValue<T>();

            List<ManifestEntry> Reset(string warning)
            {
                result.Warnings.Add(warning);
                if (!owner) return new List<ManifestEntry>();
                foreach (string file in Directory.EnumerateFiles(CacheDirectory).ToArray())
                {
                    string name = Path.GetFileName(file);
                    if (name == ManifestName || name.EndsWith(".seg", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.Ordinal))
                        TryDelete(file);
                }
                return new List<ManifestEntry>();
            }
        }

        private bool SaveManifest(string helpDirectory, List<ManifestEntry> entries, OfflineHelpBuildResult result)
        {
            var zips = new JsonArray();
            foreach (var entry in entries)
                zips.Add(new JsonObject {
                    ["path"] = entry.Path, ["name"] = entry.Name, ["size"] = entry.Size, ["modified"] = entry.Modified, ["segment"] = entry.Segment,
                    ["pages"] = entry.Pages, ["bytes"] = entry.Bytes, ["skipped"] = new JsonArray(entry.Skipped.Select(s => (JsonNode)s!).ToArray()),
                    ["tops"] = new JsonArray(entry.Tops.Select(t => (JsonNode)new JsonArray(t.Id, t.ParentId, t.Title)).ToArray()) });
            var root = new JsonObject {
                ["format"] = FormatVersion, ["release"] = ReleaseKey, ["culture"] = Culture, ["helpDirectory"] = helpDirectory, ["zips"] = zips };
            string? failure = WriteAtomic(Path.Combine(CacheDirectory, ManifestName), Encoding.UTF8.GetBytes(root.ToJsonString()));
            if (failure == null) return true;
            result.Warnings.Add("The help index manifest could not be updated now; the previous one is kept (" + failure + ").");
            return false;
        }

        // Writes through a flushed temporary file and replaces the target; a sharing violation is retried briefly. Returns null on success,
        // otherwise the failure (the old file stays in place).
        private static string? WriteAtomic(string path, byte[] content)
        {
            Guard(path);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content, 0, content.Length);
                stream.Flush(true);
            }
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 4) { Thread.Sleep(50 * attempt); continue; }
                    TryDelete(temp);
                    return ex.GetType().Name;
                }
            }
        }

        private enum ZipOutcome { Done, Retry, CapReached }

        internal sealed class ZipBudget
        {
            internal long Remaining;
            internal bool Exhausted => Remaining <= 0;
        }

        private sealed class ZipFile
        {
            internal ZipFile(string path, string name, long size, long modified) { Path = path; Name = name; Size = size; Modified = modified; }
            internal string Path { get; }
            internal string Name { get; }
            internal long Size { get; }
            internal long Modified { get; }
        }

        private sealed class ManifestEntry
        {
            internal string Path = string.Empty;
            internal string Name = string.Empty;
            internal long Size;
            internal long Modified;
            internal string Segment = string.Empty;
            internal int Pages;
            internal long Bytes;
            internal List<string> Skipped = new List<string>();
            // Toc nodes whose parent is outside this zip (the package's top level), for chapter paths across zips.
            internal List<TocNode> Tops = new List<TocNode>();
        }

        internal sealed class TocNode
        {
            internal string Id = string.Empty;
            internal string ParentId = string.Empty;
            internal string Title = string.Empty;
        }
    }
}
