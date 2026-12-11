using System;
using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Logic.Generation;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal sealed partial class GenerationTools
    {
        [McpServerTool(Name = "ExtractComponentLibrary"),
                Description("[L1][Project][FILE] Package reusable FB/FC exports as a component library. Without blockNames: read-only candidate " +
                "report (couplings, call and data-type closure, missing members). With blockNames: preview of a componentLibrary package for this " +
                "release with the original export bytes, closure types and requires, relative file names and SHA-256 only; impure, missing or " +
                "unknown members are refused. dryRun=false needs packageId, version and expectedPlanHash from the preview, plus approval; " +
                "publishes to the user package store, never overwrites. Offline; no TIA calls.")]
        public CallToolResult ExtractComponentLibrary(
            [Description("Existing absolute local directory of SimaticML .xml, SCL .scl/.udt or SIMATIC SD .s7dcl exports.")] string sourceDirectory,
            [Description("FB/FC names to package with their closure; empty returns the candidate report.")] string[] blockNames = null!,
            [Description("New package id; required with dryRun=false. Preview default components.<first block>.")] string packageId = "",
            [Description("New exact SemVer version; required with dryRun=false. Preview default 1.0.0.")] string version = "",
            [Description("true previews; false publishes the package after approval.")] bool dryRun = true,
            [Description("Exact planHash returned by a fresh preview; required for publishing.")] string expectedPlanHash = "")
        {
            var names = blockNames ?? Array.Empty<string>();
            if (names.Length == 0)
                return Run("ExtractComponentLibrary", false,
                    () => StandardPackageStore.ExtractCandidates(sourceDirectory, packageId, version, dryRun, expectedPlanHash));
            return Run("ExtractComponentLibrary", !dryRun,
                s => s.Extract(sourceDirectory, names, packageId, version, release, dryRun, expectedPlanHash));
        }
    }
}
