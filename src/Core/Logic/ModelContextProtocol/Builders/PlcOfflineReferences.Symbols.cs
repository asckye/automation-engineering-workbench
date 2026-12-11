using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static partial class PlcOfflineReferences
    {
        private static void AddAccessRows(List<Entry> entries, string target, string action, JsonArray rows, JsonObject fields)
        {
            if (entries.Count > 0 && string.IsNullOrWhiteSpace(target))
                throw new ArgumentException("Exact quoted component path required, e.g. \"Motor\".\"Run\".", nameof(target));
            bool accesses = action == "accesses";
            string prefix = target + ".";
            // A dot inside a quoted component is data. Doubled quotes inside a name keep the quote count odd.
            bool componentPrefix = accesses && target.EndsWith("\"", StringComparison.Ordinal) && target.Count(c => c == '"') % 2 == 0;
            int reads = 0, writes = 0, unknown = 0;
            foreach (var site in entries.SelectMany(e => e.Symbols))
            {
                if (!site.Name.Equals(target, StringComparison.OrdinalIgnoreCase)
                    && !(componentPrefix && site.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
                rows.Add(site.Row(action));
                if (accesses)
                {
                    if (site.AccessKind is "Read" or "ReadWrite") reads++;
                    if (site.AccessKind is "Write" or "ReadWrite") writes++;
                    if (site.AccessKind == "Unknown") unknown++;
                }
            }
            if (accesses)
            {
                fields["readCount"] = reads;
                fields["writeCount"] = writes;
                fields["unknownCount"] = unknown;
            }
        }

        private static void AddWriteOnlyRows(List<Entry> entries, JsonArray rows, JsonObject fields)
        {
            int excluded = 0;
            foreach (var group in entries.SelectMany(e => e.Symbols).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Any(s => s.AccessKind == "Unknown")) excluded++;
                else if (group.All(s => s.AccessKind == "Write"))
                    rows.Add(new JsonObject {
                        ["symbol"] = group.Key, ["writeSites"] = new JsonArray(group.Select(s => s.Row()).ToArray()),
                        ["classification"] = "No read site in supplied exports; not proof of unused data"
                    });
            }
            fields["excludedForUnknownAccess"] = excluded;
        }

        private static void AddUnresolvedRows(ReferenceIndex index, JsonArray calls, Dictionary<string, Entry[]> names, JsonArray rows, JsonObject fields)
        {
            foreach (var call in calls)
            {
                var row = call!.DeepClone().AsObject();
                int? line = (int?)row["line"];
                row.Remove("line");
                row["kind"] = "call";
                rows.Add(WithLine(row, line));
            }
            if (index.TagTables == 0)
            {
                const string reason = "No tag table export in the directory";
                fields["symbolCheck"] = "notRead";
                fields["reason"] = reason;
                index.NotRead.Add(new JsonObject { ["file"] = "", ["reason"] = reason });
                return;
            }
            fields["symbolCheck"] = "checked";
            foreach (var site in index.Entries.SelectMany(e => e.Symbols))
            {
                names.TryGetValue(site.Root, out var candidates);
                string reason;
                if (site.Member != null && candidates != null && candidates.Any(e => e.Kind == "SW.Blocks.GlobalDB"))
                {
                    if (candidates.Any(e => e.Members.Contains(site.Member))) continue;
                    reason = "No top-level Static member in the supplied GlobalDB";
                }
                else
                {
                    if (index.Tags.ContainsKey(site.Root) || candidates?.Any(e => e.Kind.StartsWith("SW.Blocks.", StringComparison.Ordinal)) == true) continue;
                    reason = "No tag or block definition in the supplied exports";
                }
                var row = site.Row(includeLine: false);
                row["kind"] = "symbol";
                row["reason"] = reason;
                rows.Add(WithLine(row, site.Line));
            }
        }
    }
}
