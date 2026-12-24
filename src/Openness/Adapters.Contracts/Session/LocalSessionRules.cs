namespace TiaMcp.Adapters.Contracts
{
    // Issue #54: a multiuser local session that TIA Portal has open is bound for reading. What a change does to the server project (markings,
    // locks, commit) was never verified, so every write is refused by the classification of OlderProjectRules, before any native call.
    public static class LocalSessionRules
    {
        public const string ReadOnlyCondition = "local-session-read-only";

        public const string State = "The bound project is a multiuser local session. The effect of changes on the server project is not verified, so the "
            + "session is bound for reading: reads, exports and previews work; saving, changing, compiling and committing are refused.";

        public static string Refusal(string operation) => operation + " was refused before it started; nothing was changed. " + State
            + " The session stays bound, so you can go on reading and exporting. Make the change in TIA Portal yourself.";

        // The classification that an older project has, without its trust in a preview flag for the writes that have no native preview.
        public static bool WorkerAllows(string name, bool readOnly, string operation, string action, bool requestPreview)
        {
            // The native code commits on every action that it does not know, so only its reads and a preview of its request pass.
            if (name == "project-lifecycle.ExecuteMultiuserSession")
                return requestPreview || action is "read" or "listServerProjects" or "readLockState" or "listLocalSessions";
            return !HasNoPreview(name) && !IgnoresPreview(operation, action)
                && OlderProjectRules.WorkerAllows(name, readOnly, operation, action, requestPreview);
        }

        // Primitives without a preview of their own. The host previews them itself and sends them only to apply.
        private static bool HasNoPreview(string name) => name is "hardware-devices.HardwareCreateDevice" or "hardware-devices.HardwareCreateCatalogDevice"
            or "hardware-devices.HardwareCreateGsdDevice" or "hardware-devices.HardwareCreateDeviceFallback"
            or "hardware-devices.HardwareLegacySetDeviceItemAttribute" or "hardware-devices.HardwareLegacySetCpuCommonSettings"
            or "hardware-network.HardwareEnsureSubnet" or "hardware-network.HardwareAttachDeviceNodeToSubnet"
            or "hardware-network.HardwareProbeConnectDeviceNodesToSubnet" or "hardware-addressing.SetHardwareIoAddress"
            or "plc-software.SeedReferenceHmi" or "project-lifecycle.ExecuteProjectScaffoldPrimitive";

        // Writes whose native code never looks at dryRun: the host previews them itself, so a preview flag does not make them a read.
        private static bool IgnoresPreview(string operation, string action) => operation is "ConnectOnlinePlc" or "DisconnectOnlinePlc"
            or "DisconnectOnlinePlcs" or "DownloadPlc" or "CompileDevice" or "CompileHmiDiagnostics" or "ImportTechnologyObjectsFromDirectory"
            or "SetPlcWatchTableModifyValue" or "ImportAlarmClasses" or "ImportAlarmTextLists" or "ImportOpcUaInterface" or "SetOpcUaInterfaceEnabled"
            or "ImportHmiConnection" or "ImportHmiScreensFromDirectory" or "ImportHmiTagTablesFromDirectory" or "ImportMasterCopyFromGlobalLibrary"
            or "SetUnifiedHmiRuntimeState" or "SetUnifiedHmiButtonEventScriptCode" or "EnsureUnifiedHmiButtonAction"
            || operation is "BuildAndImportPlcArtifact" or "RepairAndReimportPlcBlock" or "ImportPlcTagTablesFromDirectory" or "SeedProjectFromReference"
                && action is not ("softwarePath" or "readBlockTarget" or "readTypeTarget" or "readTagTableTarget");
    }
}
