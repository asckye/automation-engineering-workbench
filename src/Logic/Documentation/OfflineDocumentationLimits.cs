using System;
using System.Diagnostics;
using System.IO;

namespace TiaMcp.Logic.Documentation
{
    // Hard caps for the offline help and manuals index (4.5 batch 2, Q13). Checked against the V21 listing: 2008 topic zips, about
    // 1.45 GB compressed, largest zip about 29 MiB; V20 has 2549 zips. Tests lower the numbers to exercise each cap.
    public sealed class OfflineDocumentationLimits
    {
        public int MaximumZips { get; set; } = 5000;
        public long MaximumZipBytes { get; set; } = 64L * 1024 * 1024;
        public long MaximumEntryBytes { get; set; } = 4L * 1024 * 1024;
        public int MaximumCompressionRatio { get; set; } = 100;
        public int MaximumPages { get; set; } = 300_000;
        public long MaximumIndexBytes { get; set; } = 256L * 1024 * 1024;
        public int MaximumEntriesPerZip { get; set; } = 20_000;
        // Bytes actually decompressed from one zip (all pages and the table of contents together).
        public long MaximumZipDecompressedBytes { get; set; } = 256L * 1024 * 1024;
        // Wall-time budget of one build call, checked before every zip and every page. A zip that started the call and alone uses
        // the whole budget is recorded as skipped.
        public TimeSpan BuildBudget { get; set; } = TimeSpan.FromSeconds(20);
        // Time shared by all regexes applied to one page.
        public TimeSpan PageRegexBudget { get; set; } = TimeSpan.FromMilliseconds(250);
        // Body text kept per page for excerpts; every word of the page is still indexed.
        public int MaximumStoredTextCharacters { get; set; } = 16 * 1024;
        public int MaximumExcerptCharacters { get; set; } = 400;
        public int MaximumManualFiles { get; set; } = 200;
        public long MaximumManualFileBytes { get; set; } = 8L * 1024 * 1024;
        public long MaximumManualBytes { get; set; } = 64L * 1024 * 1024;

        // Time source of a build call (tests replace it with a fake clock) and hooks after each zip read and each indexed page.
        internal Func<Func<TimeSpan>> StartClock { get; set; } = () => { var clock = Stopwatch.StartNew(); return () => clock.Elapsed; };
        internal Action? AfterZipRead { get; set; }
        internal Action? AfterPage { get; set; }
        internal Action<string, string> ReplaceManifest { get; set; } = (temp, target) => File.Replace(temp, target, null);
    }
}
