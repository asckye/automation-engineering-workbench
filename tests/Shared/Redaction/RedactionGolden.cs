using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace TiaMcp.Engine.Tests.Redaction
{
    // Shared corpus and golden comparison for the redaction equivalence tests (ARCH-1A-2).
    // The goldens were generated on the code before the sensitive-name vocabulary was consolidated.
    internal static class RedactionGolden
    {
        internal const string Plain = "plainvalue1";
        private static readonly JsonSerializerOptions Relaxed = new JsonSerializerOptions
        { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        internal static string Root()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "manifest", "package-manifest.json"))
                    && File.Exists(Path.Combine(directory.FullName, "tests", "Shared", "Redaction", "RedactionNames.txt")))
                    return directory.FullName;
            throw new DirectoryNotFoundException("Test output must be inside this repository: " + AppContext.BaseDirectory);
        }

        internal static IReadOnlyList<string> Names()
            => File.ReadAllText(Path.Combine(Root(), "tests", "Shared", "Redaction", "RedactionNames.txt"), Encoding.UTF8)
                .Split('\n').Where(line => line.Length > 0).ToArray();

        internal static IReadOnlyList<KeyValuePair<string, string>> Payloads()
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "tests", "Shared", "Redaction", "RedactionPayloads.json"),
                Encoding.UTF8));
            return document.RootElement.EnumerateObject().Select(p => new KeyValuePair<string, string>(p.Name, p.Value.GetString()!)).ToArray();
        }

        // Stable digest placeholders: the HMAC key is created per process.
        internal static string WithoutDigests(string text) => Regex.Replace(text, "hmac-sha256:[0-9a-f]{64}", "hmac-sha256:<digest>");

        // Indented product JSON uses the platform line break; the golden stores LF.
        internal static string Capture(Func<string?> run)
        {
            try { return (run() ?? "<null>").Replace("\r\n", "\n"); }
            catch (Exception error) { return "<" + error.GetType().FullName + ">"; }
        }

        // One row per name; each column is one predicate (1 = sensitive, masked or removed).
        internal static string FlagTable(IReadOnlyList<string> columns, IEnumerable<KeyValuePair<string, bool[]>> rows)
        {
            var output = new StringBuilder();
            output.Append("{\n  \"columns\": ").Append(JsonSerializer.Serialize(columns)).Append(",\n  \"rows\": {\n");
            var ordered = rows.OrderBy(row => row.Key, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                if (ordered[i].Value.Length != columns.Count) throw new InvalidOperationException("Row width differs from the column count.");
                output.Append("    ").Append(JsonSerializer.Serialize(ordered[i].Key)).Append(": \"")
                    .Append(string.Concat(ordered[i].Value.Select(flag => flag ? '1' : '0'))).Append('"')
                    .Append(i + 1 < ordered.Length ? ",\n" : "\n");
            }
            return output.Append("  }\n}\n").ToString();
        }

        internal static string Outputs(IEnumerable<KeyValuePair<string, string>> outputs)
        {
            var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in outputs) sorted.Add(pair.Key, pair.Value);
            return JsonSerializer.Serialize(sorted, Relaxed).Replace("\r\n", "\n") + "\n";
        }

        internal static void Verify(string projectDirectory, string file, string actual)
        {
            string path = Path.Combine(Root(), projectDirectory, "Fixtures", "Redaction", file);
            bool regenerate = Environment.GetEnvironmentVariable("TIA_MCP_UPDATE_GOLDEN") == "1";
            if (regenerate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, actual, new UTF8Encoding(false));
            }
            Assert.True(File.Exists(path), "Missing redaction golden " + path + ". Generate it with TIA_MCP_UPDATE_GOLDEN=1 on unchanged code.");
            Assert.Equal(File.ReadAllText(path, new UTF8Encoding(false)), actual);
            if (regenerate) Assert.Fail($"Redaction golden {file} was regenerated. Unset TIA_MCP_UPDATE_GOLDEN and rerun to verify.");
        }
    }
}
