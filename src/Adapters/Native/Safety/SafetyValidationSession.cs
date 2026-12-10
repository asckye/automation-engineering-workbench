using System;
using System.Collections.Generic;
using Siemens.Engineering.Library.MasterCopies;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Hardware;
using TiaMcp.Adapters.Native.Hmi;

namespace TiaMcp.Adapters.Native.Safety;

internal sealed class SafetyValidationSession
{
    private readonly AdapterDomains _domains;
    private readonly SafetyValidationRequest _request;
    internal SafetyValidationSession(AdapterDomains domains, SafetyValidationRequest request)
    {
        _domains = domains;
        _request = request;
    }
    internal Siemens.Engineering.Project? CurrentProject => _domains.PlcSession.CurrentProject;
    internal IDisposable AcquireHmiEditAccess() => _domains.PlcSession.AcquireHmiEditAccess();
    internal MasterCopy ExactMasterCopy(string library, string path) => _domains.PlcSession.ExactMasterCopy(library, path);
    internal string[] HardwareOwnerPath(object item) => HardwareAddressPrimitives.HardwareOwnerPath(item);
    internal HardwareAddressingReply RunHmiStepTool(string tool, Func<HmiObject, string> action)
        => _domains.Steps.RunHmiStep(tool, values => {
            var meta = new HmiObject(values);
            try { return action(meta); }
            finally { foreach (var pair in meta) values[pair.Key] = pair.Value; }
        }, true);
    internal void RequireValidGroupPath() => Require("group");
    internal SafetyValidationNativePlan Plan()
    {
        Require("plan");
        var plan = _request.Plan;
        var properties = SafetyScalars.Values(plan.Properties);
        if (plan.Signals != null) properties["signals"] = new HmiArray(plan.Signals);
        return new SafetyValidationNativePlan { Writes = plan.Writes, WritesFile = plan.WritesFile, Properties = properties,
            ExportFlags = plan.ExportFlags, DocumentFlags = plan.DocumentFlags, ImportOption = plan.ImportOption };
    }
    private void Require(string stage)
    {
        if (_request.Faults.TryGetValue(stage, out var error)) throw new ArgumentException(error);
    }
}

internal sealed class SafetyValidationNativePlan
{
    internal bool Writes;
    internal bool WritesFile;
    internal HmiObject Properties = new HmiObject();
    internal string[] ExportFlags = Array.Empty<string>();
    internal string[] DocumentFlags = Array.Empty<string>();
    internal string ImportOption = "None";
}
