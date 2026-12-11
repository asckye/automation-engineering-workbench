using ModelContextProtocol.Protocol;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.ModelContextProtocol;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal sealed partial class OfflineAnalysisTools
    {
        private const string CompareWithLibraryDescription =
            "[L2][Validation][READ] Compare one PLC FB or FC with a block of an enabled component library (libraryBlock = lib:<packageId>/<name> " +
            "from ListStandardPackages(query)). The block is EITHER an exported file (filePath: SimaticML .xml, .scl or .s7dcl; no TIA Portal needed) " +
            "OR an exact block path in the open project (blockPath + softwarePath; exported to a temporary directory that is deleted afterwards). " +
            "Returns interface pin gaps against the library card, metrics side by side (max nesting, networks, source lines, calls), CASE state " +
            "machines with dead steps and dead ends, packaging improvement points with style-guide domain tags (guidelineProfile=plc-core, SIOS " +
            "81318674), and paged line hunks when the library block has a source. Libraries are user-supplied; nothing is saved, compiled or imported.";

        [McpServerTool(Name = "ComparePlcBlockWithLibrary"), Description(CompareWithLibraryDescription)]
        public CallToolResult ComparePlcBlockWithLibraryV4(
            [Description("libraryBlock: card ref lib:<packageId>/<name> from ListStandardPackages(query) data.matches[].ref; " +
                "the highest enabled version is used.")] string libraryBlock,
            [Description("filePath: absolute exported FB/FC document (.xml, .scl or .s7dcl); mutually exclusive with blockPath.")] string filePath = "",
            [Description("softwarePath: exact PLC software path when blockPath is used.")] string softwarePath = "",
            [Description("blockPath: exact group-qualified block path in the open project; empty for file mode.")] string blockPath = "",
            [Description("guidelineProfile: plc-core (default) adds programming-guideline hints for the block; empty skips them.")]
                string guidelineProfile = "plc-core",
            [Description("offset: zero-based offset into the line hunks.")] int offset = 0,
            [Description("limit: line hunks per page (1-500).")] int limit = 100)
            => OfflineContracts.Run("ComparePlcBlockWithLibrary",
                () => ComparePlcBlockWithLibrary(libraryBlock, filePath, softwarePath, blockPath, guidelineProfile, offset, limit),
                writes: !string.IsNullOrWhiteSpace(blockPath), current: !string.IsNullOrWhiteSpace(blockPath), offset: offset, limit: limit);

        public ResponseMessage ComparePlcBlockWithLibrary(string libraryBlock, string filePath = "", string softwarePath = "", string blockPath = "",
            string guidelineProfile = "plc-core", int offset = 0, int limit = 100)
            => OfflineToolExecution.RunOfflineAnalysisTool("ComparePlcBlockWithLibrary", meta =>
            {
                LibraryBlockComparison.ValidateArguments(libraryBlock, guidelineProfile, offset, limit);
                if (string.IsNullOrWhiteSpace(filePath) == string.IsNullOrWhiteSpace(blockPath))
                    throw new AdapterPreconditionException("Supply exactly one of filePath or blockPath.");
                // The library side resolves before any block export.
                var card = LibraryBlockComparison.Resolve(StandardPackageStore.Create(), libraryBlock);
                string? temp = null;
                try
                {
                    meta["offlineOnly"] = !string.IsNullOrWhiteSpace(filePath);
                    var path = OfflineToolExecution.ResolveCompareSide("document", filePath, blockPath, softwarePath, meta, out temp);
                    if (temp == null) meta["mayHaveWrittenFiles"] = false;
                    var parameter = temp == null ? nameof(filePath) : nameof(blockPath);
                    var result = OfflineToolExecution.ReadDocument(temp == null ? nameof(filePath) : null,
                        () => LibraryBlockComparison.Compare(card, path, parameter, guidelineProfile, offset, limit));
                    foreach (var kv in result.ToList()) meta[kv.Key] = kv.Value?.DeepClone();
                    // The envelope pages by a top-level hunk count, as for ComparePlcBlockDocuments.
                    if (result["diff"] is JsonObject d) meta["hunkCount"] = d["hunkCount"]!.DeepClone();
                    meta["apiCallSuccess"] = true;
                    int gaps = result["interfaceGaps"]!["counts"]!.AsObject().Sum(c => c.Value!.GetValue<int>());
                    var diff = result["diff"];
                    return "Compared " + result["block"]!["blockName"] + " with " + card.Reference + " (" + card.Version + "): " + gaps
                        + " interface gap(s), " + result["totalOptimizations"] + " improvement point(s); "
                        + (diff == null ? "no line diff." : diff["hunkCount"] + " line hunk(s), page offset=" + offset + " limit=" + limit + ".");
                }
                finally { OfflineToolExecution.DeleteAnalysisTempDir(temp); }
            });
    }
}
