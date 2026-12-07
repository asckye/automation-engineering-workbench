# Core protocol library

Status: Current · Last checked: 2026-12-06, master `7d064e9f`

`TiaMcp.Core.Protocol` (net48 and net10.0) holds the host and Workbench protocol primitives that use System.Text.Json: the Workbench control DTOs and framing ([WorkbenchControlProtocol](WorkbenchControlProtocol.cs), [WorkbenchControlFrames](WorkbenchControlFrames.cs)), the operator handshake ([OperatorProtocol](OperatorProtocol.cs)), per-call timing ([ToolCallTiming](ToolCallTiming.cs)) and Workbench credential references ([CredentialParameters](CredentialParameters.cs)).
Logic, FoundationHost and the Workbench reference it; ToolPipeline reaches it through Logic. It references the [Core security library](../Security/README.md) and [Adapters.Contracts](../../Adapters.Contracts/TiaMcp.Adapters.Contracts.csproj).
Contracts, adapters and PLC workers must never reference it: the adapter closure stays JSON-free, which `check-adapter-boundary` enforces.
