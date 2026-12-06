using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace TiaMcpServer.ModelContextProtocol
{
    // PublicAPI ships fragment schemas, not a complete SimaticML Document schema.
    public static class PlcSchemaValidation
    {
        private const string NamespacePrefix = "http://www.siemens.com/automation/Openness/SW/";
        private static readonly (string Stem, string Namespace, string Element)[] FragmentKinds = {
            ("SW.InterfaceSections", "Interface", "Sections"),
            ("SW.PlcBlocks.LADFBD", "NetworkSource/FlgNet", "FlgNet"),
            ("SW.PlcBlocks.SCL", "NetworkSource/StructuredText", "StructuredText"),
            ("SW.PlcBlocks.STL", "NetworkSource/STL", "StatementList"),
            ("SW.PlcBlocks.Graph", "NetworkSource/Graph", "Graph")
        };

        private static XDocument Read(byte[] bytes)
        {
            if (bytes.Length > 16 * 1024 * 1024) throw new ArgumentException("XML exceeds 16 MiB.");
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader
                .Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024
                });
            return XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        private static void RegularPath(string path)
        {
            if (!Path.IsPathRooted(path)) throw new ArgumentException("Absolute paths required.");
            string full = Path.GetFullPath(path);
            if (new Uri(full).IsUnc) throw new ArgumentException("Network paths refused; local files required.");
            for (FileSystemInfo? current = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full); current != null;
                 current = current is FileInfo file ? file.Directory : ((DirectoryInfo)current).Parent)
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Reparse paths refused.");
        }
        private static byte[] ReadBounded(string path, int maximum)
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new MemoryStream();
            var buffer = new byte[65536]; int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (output.Length + count > maximum) throw new ArgumentException("File byte budget exceeded.");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }

        internal sealed class LocalSchemas : XmlResolver
        {
            private readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<XName, (string Path, string Hash)> fragments = new Dictionary<XName, (string, string)>();
            private readonly Dictionary<XName, XmlSchemaSet> compiled = new Dictionary<XName, XmlSchemaSet>();
            public override ICredentials Credentials { set { } }
            public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
            {
                if (!absoluteUri.IsFile || absoluteUri.IsUnc || !files.TryGetValue(Path.GetFullPath(absoluteUri.LocalPath), out var bytes))
                    throw new XmlException("Only cached XSD files in the supplied schema directory may be resolved.");
                return new MemoryStream(bytes, false);
            }

            internal LocalSchemas(DirectoryInfo root, bool precompile)
            {
                if (!root.Exists) throw new DirectoryNotFoundException("PublicAPI Schemas directory missing.");
                var paths = root.EnumerateFiles("*.xsd").Take(129).ToArray();
                if (paths.Length == 0 || paths.Length > 128) throw new ArgumentException("Schema directory must contain 1..128 XSD files.");
                long total = 0;
                foreach (var xsd in paths)
                {
                    RegularPath(xsd.FullName);
                    var bytes = ReadBounded(xsd.FullName, 4 * 1024 * 1024);
                    if ((total += bytes.Length) > 32 * 1024 * 1024) throw new ArgumentException("XSD byte budget exceeded.");
                    var document = Read(bytes); // Reject DTDs before the schema resolver sees them.
                    if (precompile)
                    {
                        using var reader = document.CreateReader();
                        XmlSchema.Read(reader, RejectSchemaIssue);
                    }
                    files.Add(xsd.FullName, bytes);
                    var match = Regex.Match(xsd.Name, @"^(.+)_v([0-9]+)\.xsd$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    foreach (var kind in FragmentKinds)
                    {
                        if (!kind.Stem.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) continue;
                        string version = "v" + match.Groups[2].Value;
                        XName name = XNamespace.Get(NamespacePrefix + kind.Namespace + "/" + version) + kind.Element;
                        string path = Path.Combine(root.FullName, kind.Stem + "_" + version + ".xsd");
                        fragments.Add(name, (path, PlcDocumentEditing.Hash(bytes)));
                    }
                }
                if (precompile)
                    foreach (var name in fragments.Keys) Compile(name, RejectSchemaIssue);
            }

            private static void RejectSchemaIssue(object? sender, ValidationEventArgs issue) => throw issue.Exception;

            private XmlSchemaSet Compile(XName name, ValidationEventHandler onIssue)
            {
                if (compiled.TryGetValue(name, out var set)) return set;
                set = new XmlSchemaSet { XmlResolver = this };
                set.ValidationEventHandler += onIssue;
                set.Add(name.NamespaceName, fragments[name].Path);
                set.Compile();
                set.ValidationEventHandler -= onIssue;
                compiled.Add(name, set);
                return set;
            }

            internal JsonObject Validate(XDocument document, Action<int, string>? reportIssue = null)
            {
                var rows = new JsonArray(); var skipped = new JsonArray(); var issues = new JsonArray(); int errorCount = 0, warningCount = 0;
                var nodes = document.Descendants()
                    .Where(e => e.Name.NamespaceName.StartsWith(NamespacePrefix, StringComparison.Ordinal)
                        && (e.Parent == null || e.Parent.Name.Namespace != e.Name.Namespace)).ToArray();
                if (nodes.Length > 2000) throw new ArgumentException("Fragment budget exceeded.");
                foreach (var node in nodes)
                {
                    if (!fragments.TryGetValue(node.Name, out var schema)) {
                        skipped.Add(new JsonObject { ["element"] = node.Name.ToString(), ["reason"] = "Exact schema unavailable or fragment unsupported" });
                        continue;
                    }
                    int beforeErrors = errorCount, beforeWarnings = warningCount, line = ((IXmlLineInfo)node).LineNumber;
                    void OnIssue(object? sender, ValidationEventArgs args)
                    {
                        if (args.Severity == XmlSeverityType.Error) errorCount++; else warningCount++;
                        reportIssue?.Invoke(line, args.Message);
                        if (issues.Count < 200) issues.Add(new JsonObject { ["severity"] = args.Severity.ToString(),
                            ["element"] = node.Name.ToString(), ["message"] = args.Message });
                    }
                    var set = Compile(node.Name, OnIssue);
                    // Validate a copy of this fragment as the document element, retaining namespaces.
                    new XDocument(new XElement(node)).Validate(set, OnIssue, false);
                    rows.Add(new JsonObject { ["element"] = node.Name.ToString(), ["sourceLine"] = line,
                        ["schema"] = Path.GetFileName(schema.Path), ["schemaSha256"] = schema.Hash,
                        ["passed"] = errorCount == beforeErrors && warningCount == beforeWarnings });
                }
                return new JsonObject { ["validatedFragments"] = rows, ["skippedFragments"] = skipped, ["issues"] = issues,
                    ["errorCount"] = errorCount, ["warningCount"] = warningCount, ["issuesTruncated"] = errorCount + warningCount > issues.Count,
                    ["fragmentSchemasPassed"] = rows.Count > 0 && errorCount == 0 && warningCount == 0 && skipped.Count == 0,
                    ["wholeDocumentValidated"] = false, ["nativeImportValidated"] = false, ["networkAccessed"] = false,
                    ["scope"] =
                        "Only recognized interface/network fragments against supplied local XSDs. No full Document, cross-object semantic, CPU, native " +
                        "import or compilation validation. No missing schema is treated as a pass."
                };
            }
        }

        internal static LocalSchemas LoadForPreflight(string schemaDirectory)
        {
            // IsPathRooted also accepts drive-relative paths on Windows.
            if (Path.DirectorySeparatorChar == '\\' && (Path.GetPathRoot(schemaDirectory)?.Length ?? 0) < 3)
                throw new ArgumentException("Absolute paths required.");
            RegularPath(schemaDirectory);
            return new LocalSchemas(new DirectoryInfo(schemaDirectory), precompile: true);
        }

        public static JsonObject Validate(string filePath, string schemaDirectory)
        {
            RegularPath(filePath); RegularPath(schemaDirectory);
            var file = new FileInfo(filePath);
            if (!file.Exists || file.Length > 16 * 1024 * 1024) throw new ArgumentException("Existing XML <=16 MiB required.");
            var document = Read(ReadBounded(file.FullName, 16 * 1024 * 1024));
            return new LocalSchemas(new DirectoryInfo(schemaDirectory), precompile: false).Validate(document);
        }
    }
}
