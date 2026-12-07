# Core protocol library

Status: Current · Last checked: 2026-12-06, master `fabc7158`

`TiaMcp.Core.Protocol` (net48 and net10.0) holds the host and Workbench protocol primitives that use System.Text.Json: the Workbench control DTOs and framing ([WorkbenchControlProtocol](WorkbenchControlProtocol.cs), [WorkbenchControlFrames](WorkbenchControlFrames.cs)), the operator handshake ([OperatorProtocol](OperatorProtocol.cs)), per-call timing ([ToolCallTiming](ToolCallTiming.cs)) and Workbench credential references ([CredentialParameters](CredentialParameters.cs)).
The [V4](V4/) folder holds the V4 result contract every tool reply is built from: envelope, meta, errors and error details, paging, plans, JSON encoding, validation, result mapping, the consumer envelope and the diagnostic vocabulary. These types keep the namespace `TiaMcp.Logic.V4` until stage 5 of ADR 0056; `src/Logic/V4/` keeps the host behaviour, input admission and the other policies.
Logic, FoundationHost, Studio Core and the Workbench reference it; ToolPipeline reaches it through Logic, and the Studio bridge through Studio Core. It references the [Core security library](../Security/README.md) and [Adapters.Contracts](../../Adapters.Contracts/TiaMcp.Adapters.Contracts.csproj).
Contracts, the Foundation adapters and PLC workers (`src/Adapters/**`, `src/Adapters.Contracts`, `src/Core/Security`) must never reference it: their closure stays JSON-free, which `check-adapter-boundary` enforces. The Studio Openness adapters reach it through Studio Core; the Studio bridge already ships System.Text.Json.
