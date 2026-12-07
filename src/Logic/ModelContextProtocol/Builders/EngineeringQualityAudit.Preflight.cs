using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using TiaMcp.Adapters.Contracts;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class EngineeringQualityAudit
    {
        private sealed class Check
        {
            private int findings;
            internal bool Failed;
            internal void Record(string severity)
            {
                findings++;
                Failed |= severity == "error" || severity == "warning";
            }

            internal JsonObject Result(string id, JsonArray? notRun = null)
            {
                var result = new JsonObject { ["id"] = id, ["status"] = Failed ? "failed" : "passed", ["findings"] = findings };
                if (notRun?.Count > 0) result["notRun"] = notRun;
                return result;
            }
        }

        private sealed class ImportPreflight
        {
            internal readonly Check Syntax = new Check(), SchemaAndNames = new Check(), Semantic = new Check(), LibraryContracts = new Check();
            private readonly PlcSchemaValidation.LocalSchemas? schemas;
            private readonly Dictionary<(string Space, int Number), List<(string File, bool Auto)>> numbers = new();
            private int validatedFragments, skippedFragments;
            internal bool HasTextSources;

            internal ImportPreflight(string schemaDirectory)
            {
                if (string.IsNullOrEmpty(schemaDirectory)) return;
                try
                {
                    schemas = PlcSchemaValidation.LoadForPreflight(schemaDirectory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or XmlException
                    or XmlSchemaException or NotSupportedException or System.Security.SecurityException or UriFormatException)
                {
                    throw new AdapterPreconditionException("Supply a valid local PublicAPI Schemas folder. " + ex.Message, "schemaDirectory");
                }
            }

            internal void ValidateXml(XDocument xml, Action<int, string> issue)
            {
                if (schemas == null) return;
                var result = schemas.Validate(xml, issue);
                validatedFragments += result["validatedFragments"]!.AsArray().Count;
                skippedFragments += result["skippedFragments"]!.AsArray().Count;
            }

            internal IEnumerable<string> NumberConflicts(OfflineAnalysisLogic.BlockDocument block)
            {
                string space = block.BlockType switch {
                    "GlobalDB" or "InstanceDB" or "ArrayDB" => "DB",
                    "OB" or "FB" or "FC" or "DB" => block.BlockType,
                    _ => ""
                };
                if (space.Length == 0 || !block.Attributes.TryGetValue("Number", out var value)
                    || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) yield break;
                bool auto = block.Attributes.TryGetValue("AutoNumber", out var flag) && string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase);
                if (!numbers.TryGetValue((space, number), out var prior))
                    numbers[(space, number)] = prior = new List<(string, bool)>();
                foreach (var other in prior)
                    if (!(auto && other.Auto)) yield return $"{space} {number} also present in {other.File}.";
                prior.Add((block.SourcePath, auto));
            }

            // libraryNotRun is null when no component library is enabled: the output is then unchanged.
            internal JsonObject Result(int blocks, int skipped, bool filesTruncated, bool findingsTruncated, JsonArray? libraryNotRun = null)
            {
                var notRun = new JsonArray();
                if (schemas == null) notRun.Add("xsd: no schemaDirectory");
                if (skipped > 0) notRun.Add($"semantic: {skipped} skipped");
                if (filesTruncated) notRun.Add("files truncated (>1000)");
                if (findingsTruncated) notRun.Add("findings truncated");
                var schemaNotRun = new JsonArray();
                if (skippedFragments > 0) schemaNotRun.Add($"xsd: {skippedFragments} fragments without an exact schema");
                if (validatedFragments == 0) schemaNotRun.Add("xsd: no fragment validated");
                if (HasTextSources) schemaNotRun.Add("block numbers of text sources");
                var checks = new JsonArray(Syntax.Result("syntax", new JsonArray("SCL lint of .s7dcl / SimaticML SCL networks")),
                    SchemaAndNames.Result("schemaAndNames", schemaNotRun), Semantic.Result("semantic"));
                if (libraryNotRun != null) checks.Add(LibraryContracts.Result("libraryContracts", libraryNotRun));
                return new JsonObject {
                    ["passed"] = blocks > 0 && !Syntax.Failed && !SchemaAndNames.Failed && !Semantic.Failed && !filesTruncated && !findingsTruncated
                        && !(libraryNotRun != null && LibraryContracts.Failed),
                    ["checks"] = checks,
                    ["notRun"] = notRun
                };
            }
        }
    }
}
