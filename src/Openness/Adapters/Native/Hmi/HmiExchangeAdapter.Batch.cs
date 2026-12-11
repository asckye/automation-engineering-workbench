using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters.Native.Hmi
{
    internal sealed partial class HmiExchangeAdapter
    {
        private static HmiObject ImportItem(string target, bool success, Exception? exception = null, string? status = null)
            => BuildImportItem(target, success, exception, status, priorDispatch: false);

        private static HmiObject BuildImportItem(string target, bool success, Exception? exception, string? status, bool priorDispatch)
        {
            var evidence = new HmiObject { ["operationSuccess"] = success };
            if (status != null) evidence["status"] = status;
            if (!priorDispatch && status is ("ImportNotStarted" or "InvalidState" or "NotFound")) evidence["mayHaveChanged"] = false;
            if (exception != null)
            {
                evidence["exceptionType"] = exception.GetType().Name;
                evidence["nativeMessage"] = exception.Message;
                if (status == "ImportUnconfirmed") evidence["writeOutcomeUnknown"] = true;
                else if (exception is PlcSoftwareException portal)
                {
                    if (portal.Code is "InvalidState" or "NotFound" or "InvalidParams")
                        evidence["status"] = portal.Code == "InvalidState"
                            && portal.Message.StartsWith("HMI import target already exists:", StringComparison.Ordinal)
                            ? "ImportTargetExists" : portal.Code;
                    if (portal.Data["missingFolderPath"] is string folder) evidence["missingFolderPath"] = folder;
                    if (!priorDispatch && portal.Code == "PreconditionFailed" && portal.Data["mayHaveChanged"] is false)
                    {
                        evidence["mayHaveChanged"] = false;
                        EngineeringCredentialRules.TryRecordRefusal(portal, evidence);
                    }
                }
            }
            return new HmiObject { ["target"] = target, ["evidence"] = evidence };
        }

        internal static HmiImportBatch ImportFiles(string dir, string regexName, Action<string> import, bool stopOnFailure,
            Func<bool> projectMissing, Func<int> dispatchCount)
        {
            var batch = new HmiImportBatch();
            var items = new HmiArray();
            var notAttempted = new List<string>();
            bool unknown = false;
            int initialDispatches = dispatchCount();

            try
            {
                if (projectMissing())
                {
                    batch.Failed.Add(new HmiImportFailure { Path = dir, Error = "Project is null" });
                    items.Add(ImportItem(dir, false, status: "InvalidState"));
                }
                else if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                {
                    batch.Failed.Add(new HmiImportFailure { Path = dir, Error = "Directory not found" });
                    items.Add(ImportItem(dir, false, status: "NotFound"));
                }
                else
                {
                    var regex = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);
                    foreach (var file in Directory.EnumerateFiles(dir, "*.xml", SearchOption.TopDirectoryOnly))
                    {
                        var name = Path.GetFileNameWithoutExtension(file);
                        if (regex != null && !regex.IsMatch(name)) continue;
                        if (unknown)
                        {
                            notAttempted.Add(file);
                            continue;
                        }
                        int before = dispatchCount();
                        try { import(file); }
                        catch (Exception ex)
                        {
                            bool dispatched = dispatchCount() != before;
                            unknown |= dispatched;
                            var item = ImportItem(file, false, ex, dispatched ? "ImportUnconfirmed" : "ImportNotStarted");
                            items.Add(item);
                            string suffix = stopOnFailure || dispatched ? " Batch stopped; later matching files were not attempted." : "";
                            batch.Failed.Add(new HmiImportFailure { Path = file, Error = ex + suffix });
                            if (stopOnFailure || dispatched)
                            {
                                ((HmiObject)item["evidence"]!)["batchStopped"] = true;
                                if (!dispatched) break;
                            }
                            continue;
                        }
                        batch.Imported.Add(name);
                        items.Add(ImportItem(file, true));
                    }
                }
            }
            catch (Exception ex)
            {
                batch.Failed.Add(new HmiImportFailure { Path = dir, Error = ex.ToString() });
                items.Add(BuildImportItem(dir, false, ex, "ImportNotStarted", priorDispatch: dispatchCount() != initialDispatches));
            }
            batch.Meta = HmiMeta.Basic(batch.Failed.Count == 0, ("items", items));
            if (unknown)
            {
                batch.Meta["writeOutcomeUnknown"] = true;
                batch.Meta["notAttempted"] = notAttempted;
            }
            return batch;
        }
    }
}
