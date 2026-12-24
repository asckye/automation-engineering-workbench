using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Engineering;
using TiaMcp.Adapters.Native.Plc;
using static TiaMcp.Adapters.Native.Hmi.HmiAccessHelpers;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;

namespace TiaMcp.Adapters.Native.Hmi
{
    // The panel size of a classic device, compared with a screen file before its native import.
    internal sealed partial class HmiExchangeAdapter
    {
        // One adapter serves one call on one device. Once a screen had to be exported, the later files of a directory import use this size.
        private (int Width, int Height, string Source)? _confirmedPanelSize;

        // Native incident (TIA Portal V21; observation date not recorded; docs/reference/real-machine-ledger.md):
        // importing a classic screen whose Width / Height differ from the panel's display made TIA Portal V21
        // exit with NonRecoverableException "The screen size does not match the device" (TP700 Comfort 800x480, builder default
        // 640x480). The size is compared with an existing screen of the device (or its display attributes) before Import.
        private void GuardClassicScreenSize(object hmiSoftware, string importPath)
        {
#if HMI_UNIFIED
            if (hmiSoftware is global::Siemens.Engineering.HmiUnified.HmiSoftware)
                return;       // Unified screens scale; the crash is a classic-panel behaviour
#endif
            (int? Width, int? Height, string? Name) xml;
            try { xml = ReadScreenFile(importPath); }
            catch (System.Xml.XmlException error)
            { throw new AdapterPreconditionException("Invalid screen XML.", "importPath", true, error); }
            catch (Exception) { /* swallow(parse-fallback): unrecognized screen XML is left to the native importer for diagnosis */ return; }
            if (xml.Width == null || xml.Height == null) return;

            var failures = new List<string>();
            if ((_confirmedPanelSize ?? ReadPanelSize(hmiSoftware, xml.Name, failures)) is not { } panel)
            {
                string message = "Screen size " + xml.Width + "x" + xml.Height
                    + " could not be checked against the panel, because no source gave its size, and a mismatch makes "
                    + "TIA Portal exit (real project, crash 10); import a screen of the panel's own size first or check the panel in TIA. Checked: "
                    + string.Join("; ", failures.Distinct());
                throw new PlcSoftwareException("PreconditionFailed", message,
                    inner: AdapterPreconditionException.Failed(message, "classic-screen-size-unverifiable", null))
                    { Data = { ["mayHaveChanged"] = false } };
            }
            if (panel.Width != xml.Width || panel.Height != xml.Height)
                throw new PlcSoftwareException("InvalidParams", "Screen size " + xml.Width + "x" + xml.Height + " in the XML does not match the panel ("
                    + panel.Width + "x" + panel.Height + " from " + panel.Source
                    + "); such an import can make TIA Portal exit with NonRecoverableException (observed on V21, real project, crash 10). "
                    + "Rebuild the screen with width/height " + panel.Width + "/" + panel.Height + ".");
        }

        // The imported file and the exported screen are read alike.
        private static (int? Width, int? Height, string? Name) ReadScreenFile(string path)
        {
            var attributes = SafeXml.Load(path).Descendants().FirstOrDefault(e => e.Name.LocalName == "Hmi.Screen.Screen")?.Element("AttributeList");
            int? Number(string name)
                => int.TryParse(attributes?.Element(name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
            return (Number("Width"), Number("Height"), attributes?.Element("Name")?.Value);
        }

        private (int Width, int Height, string Source)? ReadPanelSize(object hmiSoftware, string? importedName, List<string> failures)
        {
            bool exported = false;
            var size = ReadScreenSize(hmiSoftware, importedName, failures, ref exported) ?? ReadDisplayAttributes(hmiSoftware, failures);
            // A fresh classic panel has no screen and no display attribute; the hardware catalog description of its head item
            // carries the display ("7" TFT 显示屏，800 x 480 像素").
            size ??= PanelSize(() => "hardware catalog description", failures, () => ReadPanelResolutionFromCatalog(hmiSoftware));
            if (exported) _confirmedPanelSize = size;
            return size;
        }

        private (int Width, int Height, string Source)? ReadScreenSize(object hmiSoftware, string? importedName, List<string> failures, ref bool exported)
        {
            var root = ReadChild(hmiSoftware, "ScreenFolder", failures);
            var screen = root == null ? null : FindClassicScreen(root, _ => true, failures);
            if (screen == null)
            {
                failures.Add("existing screen: " + (root == null ? "ScreenFolder is unavailable" : "none found"));
                return null;
            }
            // The name is read after the size.
            string Source() => "existing screen '" + _session.TryGetName(screen) + "'";
            if (screen is IEngineeringObject attributes)
            {
                // The export follows whatever the failure is: a COM error does not prove a lost connection, and a lost one fails the export too.
                var size = PanelSize(Source, failures, () => ReadSizeAttributes(attributes, "Width", "Height"), " Width/Height", exportFollows: true);
                if (size != null) return size;
            }
            else failures.Add(Source() + " Width/Height: the screen exposes no attributes");
            // Only a screen without a readable size is exported, at most one in a call: the one to be replaced, otherwise the first.
            screen = FindClassicScreen(root!, item => string.Equals(_session.TryGetName(item), importedName, StringComparison.OrdinalIgnoreCase), failures)
                ?? screen;
            exported = true;
            return PanelSize(() => Source() + " (exported)", failures, () => ExportScreenSize(screen));
        }

        private (int Width, int Height, string Source)? ReadDisplayAttributes(object hmiSoftware, List<string> failures)
        {
            if (hmiSoftware is not IEngineeringObject software)
            {
                failures.Add("HMI attributes: the HMI software exposes no attributes");
                return null;
            }
            foreach (var prefix in new[] { "Screen", "Display", "Resolution" })
            {
                string width = prefix + "Width", height = prefix + "Height";
                var size = PanelSize(() => "HMI attributes " + width + "/" + height, failures, () => ReadSizeAttributes(software, width, height));
                if (size != null) return size;
            }
            return null;
        }

        private static (int?, int?) ReadSizeAttributes(IEngineeringObject target, string width, string height)
            => (Convert.ToInt32(target.GetAttribute(width), CultureInfo.InvariantCulture),
                Convert.ToInt32(target.GetAttribute(height), CultureInfo.InvariantCulture));

        private static (int?, int?) ExportScreenSize(object screen)
        {
            string directory = Path.Combine(TiaMcp.Core.Protocol.Locations.DataLocations.Current.TempDirectory,
                "tia-mcp-screen-size-" + Guid.NewGuid().ToString("N"));
            try
            {
                string file = Path.Combine(directory, "screen.xml");
                Exception? failure = null;
                var export = EngineeringFileExport.Export(screen, file, true, error => failure = error, "WithDefaults");
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
                if (export["success"] is not true) throw new NotSupportedException(export["error"] as string);
                var exported = ReadScreenFile(file);
                return (exported.Width, exported.Height);
            }
            finally
            {
                try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
                catch (IOException) { /* swallow(cleanup): a locked temporary export must not replace the size or the export failure */ }
                catch (UnauthorizedAccessException) { /* swallow(cleanup): a protected temporary export must not replace the size or the export failure */ }
            }
        }

        // One failed method does not end the check; the refusal lists the reason of each.
        private (int Width, int Height, string Source)? PanelSize(Func<string> source, List<string> failures, Func<(int? Width, int? Height)> read,
            string method = "", bool exportFollows = false)
        {
            try
            {
                if (read() is { Width: > 0 and var width, Height: > 0 and var height }) return (width, height, source());
                failures.Add(source() + method + ": no positive Width and Height");
            }
            catch (Exception error)
            { /* swallow(probe-optional): an unavailable size falls back to the next panel resolution source */ Failed(source() + method, error, failures, exportFollows); }
            return null;
        }

        private void Failed(string method, Exception error, List<string> failures, bool exportFollows = false)
        {
            if (HmiReadSafety.ConnectionUnavailable(error))
            {
                if (_session.ObserveProjectClosed(error))
                {
                    var refusal = ProjectClosedState.Refusal();
                    throw new PlcSoftwareException("PreconditionFailed", refusal.Message, inner: refusal) { Data = { ["mayHaveChanged"] = false } };
                }
                // A released screen handle in an open project is one failed method; a lost connection ends the import.
                if (!exportFollows && !HmiReadSafety.DisposedObjectOnly(error))
                    ExceptionDispatchInfo.Capture((error as TargetInvocationException)?.InnerException ?? error).Throw();
            }
            failures.Add(method + ": " + error.GetBaseException().GetType().Name + ": " + EngineeringFailureDetail.ChainDiagnostic(error));
        }

        private (int?, int?) ReadPanelResolutionFromCatalog(object hmiSoftware)
        {
            // HmiTarget -> DeviceItem (HMI_RT_x) -> its Container (the head item, TypeIdentifier "OrderNumber:6AV2 124-0GC01-0AX0/17.0.0.0")
            object? item = TryGetPropertyValue(hmiSoftware, "Parent");
            string? typeIdentifier = null;
            for (int hop = 0; hop < 4 && item != null && string.IsNullOrEmpty(typeIdentifier); hop++)
            {
                typeIdentifier = TryGetPropertyValue(item, "TypeIdentifier")?.ToString();
                if (string.IsNullOrEmpty(typeIdentifier)) item = TryGetPropertyValue(item, "Container") ?? TryGetPropertyValue(item, "Parent");
            }
            if (string.IsNullOrEmpty(typeIdentifier)) throw new NotSupportedException("The device has no TypeIdentifier.");
            var catalog = (_session.CurrentPortal is { } portal ? TryGetPropertyValue(portal, "HardwareCatalog") : null)
                ?? throw new NotSupportedException("The hardware catalog is unavailable.");
            var orderNumber = typeIdentifier!.Replace("OrderNumber:", "").Split('/')[0].Trim();
            foreach (var entry in _session.FindHardwareCatalogEntries(catalog, orderNumber))
            {
                var entryIdentifier = TryGetPropertyValue(entry, "TypeIdentifier")?.ToString();
                if (!string.Equals(entryIdentifier, typeIdentifier, StringComparison.OrdinalIgnoreCase)) continue;
                var description = TryGetPropertyValue(entry, "Description")?.ToString() ?? "";
                var match = Regex.Match(description, @"(\d{3,4})\s*[x×X]\s*(\d{3,4})");
                if (match.Success)
                    return (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
            }
            throw new NotSupportedException("No description with a display resolution for " + typeIdentifier + ".");
        }

        private object? FindClassicScreen(object root, Func<object, bool> match, List<string> failures)
        {
            try { return EnumerateClassicScreens(root, failures).FirstOrDefault(match); }
            catch (Exception error) when (error is not PlcSoftwareException)
            { /* swallow(probe-optional): an unreadable screen list falls back to the next source */ Failed("existing screens", error, failures); return null; }
        }

        private IEnumerable<object> EnumerateClassicScreens(object folder, List<string> failures, int depth = 0)
        {
            if (depth > 16) yield break;
            if (ReadChild(folder, "Screens", failures) is IEnumerable screens)
                foreach (var screen in screens) if (screen != null) yield return screen;
            if (ReadChild(folder, "Folders", failures) is IEnumerable folders)
                foreach (var child in folders)
                    if (child != null) foreach (var screen in EnumerateClassicScreens(child, failures, depth + 1)) yield return screen;
        }

        private object? ReadChild(object owner, string name, List<string> failures)
        {
            try { return owner.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(owner); }
            catch (Exception error)
            { /* swallow(probe-optional): an unavailable folder property keeps the other folders and sources */ Failed(name, error, failures); return null; }
        }
    }
}
