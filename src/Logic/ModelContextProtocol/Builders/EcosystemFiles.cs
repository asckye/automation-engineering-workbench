using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace TiaMcp.Logic.ModelContextProtocol
{
    public static class EcosystemFiles
    {
        public static string RepositoryRoot()
        {
            return RepositoryRoot(AppDomain.CurrentDomain.BaseDirectory, null);
        }

        internal static string RepositoryRoot(string baseDirectory, string? configured)
        {
            return TiaMcp.Core.Protocol.Locations.BundleLayout.RequireRoot(baseDirectory, configured);
        }

        public static JsonObject ParseBundledObject(string text, string resource)
        {
            try
            {
                return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                    ?? throw new TiaMcp.Core.Protocol.Locations.BundleResourceUnavailableException(resource);
            }
            catch (JsonException) { throw new TiaMcp.Core.Protocol.Locations.BundleResourceUnavailableException(resource); }
        }

        public static JsonObject Guidance(string root, string query, string document, int offset, int limit)
        {
            if (offset < 0 || limit < 1 || limit > 500) throw new ArgumentException("offset >= 0; limit 1..500 lines/items.");
            var folder = TiaMcp.Core.Protocol.Locations.BundleLayout.RequirePath(root, "reference/siemens-openness/skills", true);
            // Use an enumerated identifier, not an arbitrary caller-controlled filesystem path.
            var files = Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories)
                .Select(p => new { Path = p, Id = p.Substring(folder.Length + 1).Replace('\\', '/') }).OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
            const string resource = "reference/siemens-openness/UPSTREAM.json";
            var provenance = ParseBundledObject(File.ReadAllText(TiaMcp.Core.Protocol.Locations.BundleLayout.RequirePath(root, resource)), resource);
            var result = new JsonObject {
                ["source"] = "siemens/tia-portal-ai-extensions", ["commit"] = provenance["commit"]!.DeepClone(),
                ["scope"] = provenance["scope"]?.DeepClone(), ["referenceDataOnly"] = true };
            int total;
            if (!string.IsNullOrEmpty(document))
            {
                var file = files.SingleOrDefault(p => p.Id == document) ?? throw new ArgumentException("Unknown document id. List first.");
                var lines = File.ReadAllLines(file.Path);
                result["document"] = document; result["content"] = string.Join("\n", lines.Skip(offset).Take(limit));
                total = lines.Length;
            }
            else
            {
                var matches = files.Where(f => string.IsNullOrEmpty(query) || f.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || File.ReadAllText(f.Path).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                result["documents"] = new JsonArray(matches.Skip(offset).Take(limit)
                    .Select(f => (JsonNode)new JsonObject { ["id"] = f.Id, ["lines"] = File.ReadLines(f.Path).Count() }).ToArray());
                total = matches.Count;
            }
            result["total"] = total; result["offset"] = offset;
            result["nextOffset"] = offset < total - limit ? (JsonNode)(offset + limit) : null;
            result["dataComplete"] = result["nextOffset"] == null;
            return result;
        }

        public static string QuoteArgument(string value) => TiaMcp.Shared.ProcessArguments.Quote(value);

        public static Task<JsonObject> Run(string executable, IEnumerable<string> arguments, string directory, string? input, int timeoutSeconds)
            => Run(executable, arguments, directory, input, timeoutSeconds, null);

        // environment entries are added to (or override) the Python encoding variables every child receives.
        public static async Task<JsonObject> Run(string executable, IEnumerable<string> arguments, string directory, string? input, int timeoutSeconds,
            IReadOnlyDictionary<string, string>? environment)
        {
            var variables = new Dictionary<string, string> { ["PYTHONIOENCODING"] = "utf-8", ["PYTHONUTF8"] = "1" };
            if (environment != null)
                foreach (var item in environment) variables[item.Key] = item.Value;
            var result = await TiaMcp.Shared.LocalProcess.Run(executable, arguments, directory, input, timeoutSeconds,
                environment: variables).ConfigureAwait(false);
            return new JsonObject { ["success"] = result.Success, ["exitCode"] = result.ExitCode, ["timedOut"] = result.TimedOut,
                ["stdout"] = result.Stdout, ["stderr"] = result.Stderr, ["outputTruncated"] = result.OutputTruncated,
                ["dataComplete"] = result.DataComplete, ["effectsMayHaveOccurred"] = true };
        }
    }
}
