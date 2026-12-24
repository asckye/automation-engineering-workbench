using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.Globalization;
using Siemens.Engineering.Hmi.RuntimeScripting;
using Siemens.Engineering.Hmi.Screen;
using Siemens.Engineering.Hmi.Tag;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Plc;
using TiaMcp.Adapters.Reflection;
using static TiaMcp.Adapters.Native.Hmi.HmiAccessHelpers;
#if HMI_UNIFIED
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiTags;
#endif
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Security;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Adapters.Native.Hmi
{
    internal sealed partial class HmiExchangeAdapter
    {
        private readonly HmiSession _session;

        public HmiExchangeAdapter(HmiSession session) => _session = session;

        #region software - HmiExchange

        public List<string>? GetHmiScreens(string softwarePath)
        {
            if (_session.IsProjectNull()) return null;
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) return null;
            return HmiScreenTraversal.ListNames(softwareContainer.Software);
        }

        public List<string>? GetHmiTagTables(string softwarePath)
        {
            if (_session.IsProjectNull()) return null;
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) return null;
            var sw = softwareContainer.Software;
            return HmiExchangePolicy.TagTables(sw).Select(table => table.Path).ToList();
        }

        public List<string>? GetHmiTags(string softwarePath, string tagTableName = "")
        {
            if (!string.IsNullOrWhiteSpace(tagTableName)) EngineeringInputValidation.NameOrAbsolutePath(tagTableName);
            if (_session.IsProjectNull()) return null;
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) return null;
            return HmiExchangePolicy.TagNames(softwareContainer.Software, tagTableName);
        }

        public List<string>? GetHmiConnections(string softwarePath)
        {
            if (_session.IsProjectNull()) return null;
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) return null;
            var sw = softwareContainer.Software;
            var connections = TryGetPropertyValue(sw, "Connections");
            if (connections == null) return new List<string>();
            return _session.TryListNamesFromCollection(connections, Array.Empty<string>(), "Connections");
        }

        public HmiObject ExportHmiScreen(string softwarePath, string screenName, string exportPath, string exportOptions = "WithDefaults")
        {
            if (_session.IsProjectNull()) throw new PlcSoftwareException("InvalidState", "Project is null");
            HmiExchangePolicy.ExportOption(exportOptions);
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) throw new PlcSoftwareException("NotFound", $"HMI software not found: {softwarePath}");

            HmiExchangePolicy.RequireClassic(softwareContainer.Software);

            var screen = HmiExactAccess.Screen(softwareContainer.Software, screenName);
            if (screen == null) throw new PlcSoftwareException("NotFound", $"HMI screen not found: {screenName}");

            var export = HmiFiles.Export(screen, exportPath, exportOptions);
            export["operationSuccess"] = export["success"]?.DeepClone();
            return export;
        }

        public HmiObject ExportHmiTagTable(string softwarePath, string tagTableName, string exportPath, string exportOptions = "WithDefaults")
        {
            if (_session.IsProjectNull()) throw new PlcSoftwareException("InvalidState", "Project is null");
            HmiExchangePolicy.ExportOption(exportOptions);
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) throw new PlcSoftwareException("NotFound", $"HMI software not found: {softwarePath}");

            HmiExchangePolicy.RequireClassic(softwareContainer.Software);

            var sw = softwareContainer.Software;
            var table = _session.TryFindHmiTagTable(sw, tagTableName);
            if (table == null) throw new PlcSoftwareException("NotFound", $"HMI tag table not found: {tagTableName}");

            var export = HmiFiles.Export(table, exportPath, exportOptions);
            export["operationSuccess"] = export["success"]?.DeepClone();
            return export;
        }

        public HmiObject ExportHmiConnection(string softwarePath, string connectionName, string exportPath, string exportOptions = "WithDefaults")
        {
            if (_session.IsProjectNull()) throw new PlcSoftwareException("InvalidState", "Project is null");
            HmiExchangePolicy.ExportOption(exportOptions);
            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) throw new PlcSoftwareException("NotFound", $"HMI software not found: {softwarePath}");

            HmiExchangePolicy.RequireClassic(softwareContainer.Software);

            var sw = softwareContainer.Software;
            var connections = TryGetPropertyValue(sw, "Connections");
            if (connections == null) throw new PlcSoftwareException("NotFound", $"HMI Connections collection not found on '{softwarePath}'");

            var connection = _session.FindExistingByName(connections, connectionName);
            if (connection == null) throw new PlcSoftwareException("NotFound", $"HMI connection not found: {connectionName}");

            var export = HmiFiles.Export(connection, exportPath, exportOptions);
            export["operationSuccess"] = export["success"]?.DeepClone();
            return export;
        }

        public HmiExportProgram
            ? ExportHmiProgram(string softwarePath, string exportDir, bool exportScreens = true, bool exportTagTables = true, string exportOptions =
                "WithDefaults")
        {
            if (_session.IsProjectNull()) return null;

            var exported = new List<string>();
            var failed = new List<string>();
            var items = new HmiArray();

            HmiExchangePolicy.ExportOption(exportOptions);
            HmiExchangePolicy.RequireClassic(_session.ResolveHmiSoftwareOrThrow(softwarePath));
            ExportFolderRefusal.CreateDirectory(exportDir);

            if (exportScreens)
            {
                var screens = GetHmiScreens(softwarePath) ?? new List<string>();
                foreach (var s in screens)
                {
                    var safe = _session.MakeSafeFileName(s);
                    var outPath = Path.Combine(exportDir, $"screen_{safe}.xml");
                    try {
                        var result = ExportHmiScreen(softwarePath, s, outPath, exportOptions);
                        // Before any file: a folder that TIA Portal cannot write refuses the whole export.
                        if (exported.Count == 0) ExportFolderRefusal.ThrowRecorded(result);
                        if (result["success"]!.GetValue<bool>()) exported.Add(outPath);
                        else failed.Add(result.ToJsonString()); items.Add(new HmiObject { ["target"] = "screen:" + s, ["evidence"] = result.DeepClone() });
                    }
                    catch (PlcSoftwareException) { /* swallow(native-fallback): batch export records the failed object and continues with remaining entries */ failed.Add($"screen:{s}"); items.Add(new HmiObject { ["target"] = "screen:" + s, ["evidence"] = new HmiObject { ["operationSuccess"] = false } }); }
                }
            }

            if (exportTagTables)
            {
                var tables = GetHmiTagTables(softwarePath) ?? new List<string>();
                foreach (var t in tables)
                {
                    var safe = _session.MakeSafeFileName(t);
                    var outPath = Path.Combine(exportDir, $"tagtable_{safe}.xml");
                    try {
                        var result = ExportHmiTagTable(softwarePath, t, outPath, exportOptions);
                        if (exported.Count == 0) ExportFolderRefusal.ThrowRecorded(result);
                        if (result["success"]!.GetValue<bool>()) exported.Add(outPath);
                        else failed.Add(result.ToJsonString()); items.Add(new HmiObject { ["target"] = "tagtable:" + t, ["evidence"] = result.DeepClone() });
                    }
                    catch (PlcSoftwareException) { /* swallow(native-fallback): batch export records the failed object and continues with remaining entries */ failed.Add($"tagtable:{t}"); items.Add(new HmiObject { ["target"] = "tagtable:" + t, ["evidence"] = new HmiObject { ["operationSuccess"] = false } }); }
                }
            }

            return new HmiExportProgram { Exported = exported, Failed = failed, Items = items };
        }

        internal void CheckScreenImportTarget(string softwarePath, string folderPath)
        {
            var software = _session.ResolveHmiSoftwareOrThrow(softwarePath);
            HmiExchangePolicy.RequireClassic(software);
            var root = TryGetPropertyValue(software, "ScreenFolder")
                ?? throw new PlcSoftwareException("NotFound", "Screen folder unavailable on " + softwarePath + ": " + folderPath);
            HmiExchangePolicy.Folder(root, folderPath);
        }

        public void ImportHmiScreen(string softwarePath, string folderPath, string importPath, bool overwrite = false)
        {
            if (_session.IsProjectNull())
                throw new PlcSoftwareException("InvalidState",
                    "No project is open. If a project is already open in the TIA Portal UI, call AttachOpenProject(projectName); otherwise call " +
                    "OpenProject(path) for a local .apXX project, or CreateProject to start a new one. (ConnectPortal is attempted automatically.)");

            var readSoftware = _session.GetHmiImportSoftwareReader(softwarePath);
            if (readSoftware() == null) throw new PlcSoftwareException("NotFound", $"HMI software not found: {softwarePath}");

            LastImportNotes = null;
            HmiExchangePolicy.RequireClassic(readSoftware()!);
            try
            {
                var sw = readSoftware()!;
                // The guard precedes this item's mutation. The session flag also accounts for earlier directory items.
                GuardClassicScreenSize(sw, importPath);

                object rootGroup = TryGetPropertyValue(sw, "ScreenFolder")
                    ?? throw new PlcSoftwareException("NotFound", "ScreenFolder unavailable.");
                var group = HmiExchangePolicy.Folder(rootGroup, folderPath);
                var screens = TryGetPropertyValue(group, "Screens")
                    ?? throw new PlcSoftwareException("NotFound", "Screens collection unavailable: " + folderPath);
                HmiExchangePolicy.BeforeImport(screens, importPath, "Hmi.Screen.Screen", overwrite);

                int before = _session.ImportDispatchCount;
                if (_session.TryImportEngineeringObjectIntoCollection(screens, importPath, out _, out var err, overwrite))
                    return;

                // A failed native call can already have modified the project. Its error text is not
                // proof of rollback: never strip attributes and replay an import after failure.
                throw new PlcSoftwareException("ImportFailed", (err ?? "ImportHmiScreen failed")
                    + (_session.ImportDispatchCount == before ? ""
                        : " The project may have changed. No automatic retry was attempted; inspect the project before another import."));
            }
            catch (PlcSoftwareException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PlcSoftwareException("ImportFailed", ex.Message, null, ex);
            }
        }

        // Notes of the last ImportHmiScreen, retained for compatibility with the tool wrapper.
        public string? LastImportNotes { get; private set; }

        internal void CheckTagImportTarget(string softwarePath, string folderPath)
        {
            var software = _session.ResolveHmiSoftwareOrThrow(softwarePath);
            HmiExchangePolicy.RequireClassic(software);
            TagTablesForImport(software, folderPath);
        }

        private object TagTablesForImport(object software, string folderPath)
        {
            var group = HmiExchangePolicy.Folder(_session.TryGetHmiTagRoot(software), folderPath);
            return TryGetPropertyValue(group, "TagTables")
                ?? throw new PlcSoftwareException("NotFound", "TagTables collection unavailable: " + folderPath);
        }

        public void ImportHmiTagTable(string softwarePath, string folderPath, string importPath, bool overwrite = false)
        {
            if (_session.IsProjectNull())
                throw new PlcSoftwareException("InvalidState",
                    "No project is open. If a project is already open in the TIA Portal UI, call AttachOpenProject(projectName); otherwise call " +
                    "OpenProject(path) for a local .apXX project, or CreateProject to start a new one. (ConnectPortal is attempted automatically.)");

            var readSoftware = _session.GetHmiImportSoftwareReader(softwarePath);
            if (readSoftware() == null) throw new PlcSoftwareException("NotFound", $"HMI software not found: {softwarePath}");

            HmiExchangePolicy.RequireClassic(readSoftware()!);
            try
            {
                var tables = TagTablesForImport(readSoftware()!, folderPath);
                HmiExchangePolicy.BeforeImport(tables, importPath, "Hmi.Tag.TagTable", overwrite);

                if (_session.TryImportEngineeringObjectIntoCollection(tables, importPath, out _, out var err, overwrite))
                    return;

                throw new PlcSoftwareException("ImportFailed", err ?? "ImportHmiTagTable failed");
            }
            catch (PlcSoftwareException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PlcSoftwareException("ImportFailed", ex.Message, null, ex);
            }
        }

        public void ImportHmiConnection(string softwarePath, string importPath, bool overwrite = false)
        {
            if (_session.IsProjectNull())
                throw new PlcSoftwareException("InvalidState",
                    "No project is open. If a project is already open in the TIA Portal UI, call AttachOpenProject(projectName); otherwise call " +
                    "OpenProject(path) for a local .apXX project, or CreateProject to start a new one. (ConnectPortal is attempted automatically.)");

            var softwareContainer = _session.GetSoftwareContainer(softwarePath);
            if (softwareContainer?.Software == null) throw new PlcSoftwareException("NotFound", $"HMI software not found: {softwarePath}");

            HmiExchangePolicy.RequireClassic(softwareContainer.Software);
            try
            {
                var sw = softwareContainer.Software;
                var connections = TryGetPropertyValue(sw, "Connections");
                if (connections == null)
                    throw new PlcSoftwareException("NotFound", $"Connections collection not found. swType={sw.GetType().FullName}");

                HmiExchangePolicy.BeforeImport(connections, importPath, "Hmi.Communication.Connection", overwrite);

                if (_session.TryImportEngineeringObjectIntoCollection(connections, importPath, out _, out var err, overwrite))
                    return;

                throw new PlcSoftwareException("ImportFailed", err ?? "ImportHmiConnection failed");
            }
            catch (PlcSoftwareException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PlcSoftwareException("ImportFailed", ex.Message, null, ex);
            }
        }

        public HmiImportBatch ImportHmiScreensFromDirectory(string softwarePath, string folderPath, string dir, string regexName = "", bool overwrite = false)
            => ImportDirectory(softwarePath, dir, regexName, file => ImportHmiScreen(softwarePath, folderPath, file, overwrite), stopOnFailure: true);

        public HmiImportBatch ImportHmiTagTablesFromDirectory(string softwarePath, string folderPath, string dir, string regexName = "", bool overwrite = false)
            => ImportDirectory(softwarePath, dir, regexName, file => ImportHmiTagTable(softwarePath, folderPath, file, overwrite), stopOnFailure: false);

        private HmiImportBatch ImportDirectory(string softwarePath, string dir, string regexName, Action<string> import, bool stopOnFailure)
        {
            if (!_session.IsProjectNull()) HmiExchangePolicy.RequireClassic(_session.ResolveHmiSoftwareOrThrow(softwarePath));
            return ImportFiles(dir, regexName, import, stopOnFailure, _session.IsProjectNull, () => _session.ImportDispatchCount);
        }

        #endregion
    }
}
