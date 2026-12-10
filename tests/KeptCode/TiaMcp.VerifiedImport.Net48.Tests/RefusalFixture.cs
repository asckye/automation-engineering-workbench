extern alias plcpathfixture;
using Siemens.Engineering;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Online;
using TiaMcp.Adapters.Native.Plc;
using TiaMcp.Adapters.Native.Vci;
using TiaMcp.PlcWorker;

namespace TiaMcp.Engine.Tests;

internal static class RefusalFixture
{
    internal static object Reply(string scenario)
    {
        var parts = scenario.Split('/');
        switch (parts[0])
        {
            case "unbound-step":
                return new TiaMcp.Adapters.PlcFoundationEngine { Bound = false }.RunHmiStep("SetDeviceAddress",
                    _ => throw new InvalidOperationException("Unexpected native write."), requiresProject: true);
            case "device-lookup":
                var devices = new[] { new Siemens.Engineering.HW.Device { Name = "PLC" }, new Siemens.Engineering.HW.Device { Name = "PLC" } };
                object? lookupMayHaveChanged = null;
                var wire = new TiaMcp.Adapters.PlcFoundationEngine().RunHmiStep("SetDeviceAddress", _ => {
                    try
                    {
                        var device = TiaMcp.Adapters.Native.Hardware.ProjectDeviceWalk.FindDevice(devices, null, null, parts[1])
                            ?? throw TiaMcp.Adapters.Native.Hardware.ProjectDeviceWalk.MissingDevice(devices, null, null, new[] { parts[1] });
                        return device.Name;
                    }
                    catch (Exception lookup) when (lookup is HardwareAddressingException or PlcSoftwareException)
                    {
                        lookupMayHaveChanged = lookup.Data["mayHaveChanged"];
                        throw;
                    }
                }, requiresProject: true);
                return new { Reply = wire, LookupMayHaveChanged = lookupMayHaveChanged };
            case "ManagePlcSoftwareUnit":
                var session = new plcpathfixture::TiaMcp.Adapters.PlcFoundationEngine("17");
                var steps = new TiaMcp.Adapters.PlcFoundationEngine();
                session.Step = (tool, operation) => steps.RunHmiStep(tool, operation, true, writing: false);
                session.Plc.UnitProvider.UnitGroup.Units.Add(new() { Name = "Existing" });
                return session.Artifacts.ManagePlcSoftwareUnit("PLC", "create", "Existing", "", "", new(), true, "unit", [], "", "", "", "");
            case "ManageDeviceUserGroup":
                return new TiaMcp.Adapters.PlcFoundationEngine().RunHmiStep(scenario, meta => {
                    var root = new { DeviceGroups = new[] { new { Name = "Source" }, new { Name = "Existing" } } };
                    TiaMcp.Adapters.Hardware.HardwareGroupOperations.Manage(root, "Source", "rename", "Existing", true, "Devices", "DeviceGroups", meta);
                    return "Renamed";
                }, true, writing: false);
            case "SetDeviceItemIoAddress":
            case "SetDeviceItemAttribute":
            case "SetPlcCpuSettings":
                var hardware = new TiaMcp.Adapters.PlcFoundationEngine();
                var setterError = new EngineeringException();
                setterError.MessageData.Text = "Setter refused";
                setterError.MessageData.DetailText = parts[0] == "SetDeviceItemIoAddress"
                    ? "The start address is outside the CPU address range." : "The selected attribute is read-only.";
                if (parts[0] == "SetDeviceItemIoAddress")
                {
                    var address = new Siemens.Engineering.HW.Address { IoType = Siemens.Engineering.HW.AddressIoType.Input, StartAddress = 2, Length = 1 };
                    hardware.Module.Addresses.Add(address);
                    address.OnSet = () => {
                        if (parts.Length > 1) hardware.Module.Addresses.Clear();
                        throw setterError;
                    };
                    return hardware.HardwareDevice.SetHardwareIoAddress("PLC/IO", "Input", 8);
                }
                hardware.Module.SetValue = _ => throw setterError;
                return parts[0] == "SetDeviceItemAttribute" ? hardware.HardwareDevice.HardwareLegacySetDeviceItemAttribute("PLC/IO", "Value", "8")
                    : hardware.HardwareDevice.HardwareLegacySetCpuCommonSettings("PLC/IO",
                        new() { ["Value"] = new HardwareScalar { Kind = "number", Text = "8" } });
            case "verified-compile": return VerifiedCompileTests.Run(parts[1]);
            case "verified-refusal": return VerifiedRefusalTests.Run(parts[1], parts.Length > 2 ? parts[2] : "17");
            case "CreatePlcTag":
            case "CreatePlcTagTable":
            case "CreatePlcUserConstant":
            case "ImportPlcTagTable": return Tag(parts[0], parts.Length == 1 ? "unchanged" : parts[1]);
            case "CreatePlcInstanceDb":
                var group = new PlcBlockGroup();
                group.Blocks.Creating = _ => { };
                var engine = new TiaMcp.Adapters.PlcFoundationEngine();
                var step = engine.RunHmiStep(scenario, meta => {
                    meta["mayHaveChanged"] = true;
                    PlcOrganisationAdapter.CreateInstanceDb(group, "DriveDB", true, 0, new FB(), meta);
                    return "Created";
                }, requiresProject: true);
                return new PlcSoftwareReply { Message = step.Message, Meta = step.Meta,
                    MayHaveChanged = step.MayHaveChanged, OutcomeUnknown = step.OutcomeUnknown };
            case "CreateVersionControlWorkspace":
                var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
                try
                {
                    var vci = new VersionControlAdapter { Creating = _ => { } };
                    return VersionControlAdapter.WithWriteOutcome(new VersionControlRequest { Operation = scenario, DryRun = false },
                        vci.CreateVersionControlWorkspace("Line", dir.FullName, false));
                }
                finally { dir.Delete(); }
            default: return Online(scenario);
        }
    }

    private static object Tag(string tool, string outcome)
    {
        var group = new PlcTagTableGroup();
        var table = new PlcTagTable();
        void Inject<T>(NamedObjects<T> composition) where T : PlcObject, new() => composition.OnCreate = item => {
            if (outcome == "changed") composition.Add(item);
            if (outcome == "unreadable") composition.Unreadable = true;
            throw new EngineeringException();
        };
        Inject(group.TagTables);
        Inject(table.Tags);
        Inject(table.UserConstants);
        try
        {
            switch (tool)
            {
                case "CreatePlcTag": PlcTagWrites.CreateTag(table, "Ready", "Bool", "%M0.0"); break;
                case "CreatePlcUserConstant": PlcTagWrites.CreateConstant(table, "Ready", "Bool", "true"); break;
                case "CreatePlcTagTable": PlcTagWrites.CreateTable(group, "Signals"); break;
                case "ImportPlcTagTable": TagWriteRefusalTests.Import(group.TagTables); break;
            }
        }
        catch (EngineeringException error)
        {
            var failure = WorkerFailurePolicy.Classify(error, enteredOperation: true, readOnly: false);
            return new { error.Message, failure.Code, Outcome = failure.Outcome.ToString(), Evidence = WorkerJson.Evidence(error) };
        }
        throw new InvalidOperationException("Expected a refused tag write.");
    }

    private static OnlineReply Online(string scenario)
    {
        var adapter = new OnlineDownloadAdapter();
        var session = adapter.FixtureSession;
        var provider = session.Online;
        provider.ReadSequence(OnlineState.Offline);
        var interfaces = provider.Configuration.Modes[0].PcInterfaces;
        string target = "";
        const string ip = "192.0.2.3";
        var parts = scenario.Split('/');
        switch (parts[0])
        {
            case "online-state":
                if (parts[1] == "no-provider") session.Failure = "provider";
                else provider.ReadSequence(State(parts[1]));
                return OnlineCompletionPolicy.Complete(new OnlineRequest { Operation = "GetOnlineState" }, adapter.GetOnlineState("PLC"), true);
            case "multi-interface":
                provider.ReadSequence(OnlineState.Offline, OnlineState.Online);
                interfaces[0].TargetInterfaces[0].Addresses.FindUnavailable = true;
                interfaces.Add(new ConfigurationPcInterface("Second LAN"));
                break;
            case "missing-rh":
                session.Failure = "no-rh";
                provider.ReadSequence(OnlineState.Online);
                target = "primary";
                break;
            case "non-rh-plc":
                session.Failure = "no-rh";
                target = "backup";
                break;
            case "standard-plc":
                provider.ReadSequence(OnlineState.Offline, OnlineState.Online);
                session.Failure = "no-rh";
                break;
            case "apply-false":
                provider.Configuration.Apply = () => false;
                break;
            case "disconnect":
                provider.Disconnect = () => { };
                break;
            case "disconnect-refused":
                provider.Disconnect = () => throw new InvalidOperationException("Offline transition refused.");
                break;
            case "connect-return":
                var result = (OnlineState)Enum.Parse(typeof(OnlineState), parts[1]);
                provider.Connect = () => result;
                provider.ReadSequence(new OnlineState?[] { OnlineState.Offline }.Concat(parts.Skip(2).Select(State)).ToArray());
                break;
            case "rh-primary":
            case "rh-backup":
            case "rh-primary-refused":
                target = parts[0] == "rh-backup" ? "backup" : "primary";
                session.Redundant.Configuration.Modes[0].PcInterfaces[0].TargetInterfaces[0].Addresses.Create(ip);
                if (parts[0] != "rh-primary-refused")
                {
                    var returned = (OnlineState)Enum.Parse(typeof(OnlineState), parts[1]);
                    var observed = (OnlineState)Enum.Parse(typeof(OnlineState), parts[2]);
                    session.Redundant.PrimaryState = target == "primary" ? observed : returned;
                    session.Redundant.BackupState = target == "backup" ? observed : returned;
                    session.Redundant.Connect = () => returned;
                }
                break;
            case "connect-throw":
                provider.Connect = () => throw new InvalidOperationException("Online transition refused.");
                provider.ReadSequence(OnlineState.Offline, State(parts[1]));
                break;
            case "disconnect-missing":
                session.Failure = "provider";
                break;
            case "disconnect-read-before":
                provider.ReadSequence(null, OnlineState.Online);
                break;
            case "disconnect-return":
                provider.Disconnect = () => { };
                provider.ReadSequence(parts.Skip(1).Select(State).ToArray());
                break;
            case "disconnect-throw":
                provider.Disconnect = () => throw new InvalidOperationException("Offline transition refused.");
                provider.ReadSequence(parts.Skip(1).Select(State).ToArray());
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        bool disconnect = scenario.StartsWith("disconnect", StringComparison.Ordinal);
        var request = new OnlineRequest { Operation = disconnect ? "DisconnectOnlinePlc" : "ConnectOnlinePlc", DryRun = false };
        object value = disconnect ? (object)adapter.GoOffline("PLC") : adapter.GoOnline("PLC", ip, null, null, null, target, null, false);
        if (scenario == "disconnect-return/Online/Online/Offline" && session.PollMilliseconds != OnlineTransitionPolicy.ConnectPollMilliseconds)
            throw new InvalidOperationException("GoOffline must wait one poll interval before re-reading Online.");
        return OnlineCompletionPolicy.Complete(request, value, true);
    }

    private static OnlineState? State(string name) => name == "unreadable" ? null : (OnlineState)Enum.Parse(typeof(OnlineState), name);
}
