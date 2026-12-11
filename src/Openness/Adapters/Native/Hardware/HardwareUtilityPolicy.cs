using System;
using TiaMcp.Adapters.Contracts;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace TiaMcp.Adapters.Hardware
{
    internal static class HardwareUtilityPolicy
    {
        internal static string RequireOneOf(string value, string[] allowed, string parameter) => HardwareServicesPolicy.RequireOneOf(value, allowed, parameter);
        internal static List<string> FindPlugModuleTypes(string query, List<string> attempts, Func<string, IEnumerable<string>?> find)
        {
            string operation = $"ModuleInformationProvider.FindModuleTypes('{query}')";
            attempts.Add(operation);
            var types = (find(query) ?? Array.Empty<string>()).Where(type => !string.IsNullOrWhiteSpace(type)).Distinct(StringComparer.Ordinal).ToList();
            attempts[attempts.Count - 1] = operation + " -> " + (types.Count == 0 ? "no installed types"
                : string.Join(", ", types.Take(12)) + (types.Count > 12 ? ", ..." : ""));
            return types;
        }

        // Issue #30: catalog article numbers carry lower-case 'x' for positions the catalog leaves open (PM240-2
        // '6SL3210-1PE21-1ULx'); such a position accepts any letter or digit of the requested number. Upper-case 'X' is a literal
        // ('6ES7 221-3BD30-0XB0'). Spaces are ignored on both sides; every other position, '-' included, must agree ignoring case.
        internal static bool ArticleNumberMatches(string catalogArticle, string requested)
        {
            string catalog = (catalogArticle ?? "").Replace(" ", "");
            string wanted = (requested ?? "").Replace(" ", "");
            if (catalog.Length == 0 || catalog.Length != wanted.Length) return false;
            for (int i = 0; i < catalog.Length; i++)
            {
                if (char.ToUpperInvariant(catalog[i]) == char.ToUpperInvariant(wanted[i])) continue;
                if (catalog[i] == 'x' && char.IsLetterOrDigit(wanted[i])) continue;
                return false;
            }
            return true;
        }

        internal const int WildcardCandidateLimit = 12;

        // The candidates are only listed in the refusal (the first WildcardCandidateLimit, then "; ..."); the caller passes one back as
        // the exact TypeIdentifier (no guessed type).
        internal static List<string> WildcardCandidates(IEnumerable<(string? Article, string? TypeIdentifier)> rows, string requested)
            => rows.Where(row => !string.IsNullOrWhiteSpace(row.TypeIdentifier) && ArticleNumberMatches(row.Article ?? "", requested))
                .Select(row => row.TypeIdentifier!).Distinct(StringComparer.Ordinal).OrderBy(type => type, StringComparer.Ordinal).ToList();

        private static void RequireName(string value, string parameter, int max = 256)
            {
                if (string.IsNullOrWhiteSpace(value) || value.Length > max || value.Trim() != value)
                    throw new ArgumentException("Exact nonempty " + parameter + " required (max " + max + " chars, no surrounding whitespace).");
            }
        private static void RequireAbsoluteNewFile(string filePath, string parameter)
            { if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath)) throw new ArgumentException("Absolute " + parameter + " required."); }
        // ---- hardware utilities (ProjectBase.HwUtilities) --------------------------------------------------------------------
        internal static readonly string[] HardwareUtilityActions = {
            "list", "findModuleTypes", "findContainerTypes", "normalizeTypeIdentifier", "exportOpcUa", "exportCardReaderPsc" };
        internal const string ModuleInformationProviderId = "ModuleInformationProvider";
        internal const string OpcUaExportProviderId = "OPCUAExportProvider";        // official page: project.HwUtilities.Find("OPCUAExportProvider")
        internal const string CardReaderPscProviderId = "CardReaderPscProvider";

        internal static void ValidateDevicePath(string[] names)
        {
            if (names == null || names.Length < 1 || names.Length > 64 || names.Any(string.IsNullOrWhiteSpace))
                throw HardwareServicesPolicy.Argument("devicePathJson", "needs 1-64 exact nonempty names.");
        }
        internal static void ValidateHardwareUtilityRequest(string action, string typeIdentifier, string[] devicePathJson, string filePath, string password,
                bool dryRun)
        {
            RequireOneOf(action, HardwareUtilityActions, "action");
            bool needsType = action == "findModuleTypes" || action == "findContainerTypes" || action == "normalizeTypeIdentifier";
            if (needsType) RequireName(typeIdentifier, "typeIdentifier", 512); else if (!string.IsNullOrEmpty(typeIdentifier))
                throw new ArgumentException("typeIdentifier applies to findModuleTypes / findContainerTypes / normalizeTypeIdentifier only.");
            if (action == "exportOpcUa" || action == "exportCardReaderPsc") { ValidateDevicePath(devicePathJson); RequireAbsoluteNewFile(filePath, "filePath");
            }
            else if (!string.IsNullOrEmpty(filePath)) throw new ArgumentException("filePath applies to the export actions only.");
            if (action == "exportOpcUa" && !filePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("exportOpcUa writes an OPC UA XML file; filePath must end with .xml.");
            if (action == "exportCardReaderPsc" && !filePath.EndsWith(".psc", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("exportCardReaderPsc writes a .psc file; filePath must end with .psc.");
            EngineeringCredentialRules.ValidateHardwareUtilityPassword(action, password);
        }
    }
}
