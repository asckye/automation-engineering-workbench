# Shared host utilities

Status: Current · Last checked: 2026-12-06, master `2e24e8ab`

This directory contains source shared by host, worker, adapter and Workbench projects. Consumers select the files they compile. [Host](Host) contains only [EnvironmentDoctor](Host/EnvironmentDoctor.cs); the host tool sources are in [Host sources](../Host). [ToolPipeline](../ToolPipeline/TiaMcp.ToolPipeline.csproj) compiles the [MCP pipeline](../Host/Pipeline). Native implementations live in [Adapters/Native](../Adapters/Native) and API-independent contracts in [Adapters.Contracts](../Adapters.Contracts).

All eight releases use FoundationHost with a PLC worker per MCP session and public profile `plc-foundation`. The Workbench project UI uses the MCP operator channel; the retained Studio bridge still calls Openness for its legacy path. [PrepareBuild](../../build-tools/release/PrepareBuild.cs) builds the matching hosts, workers, adapters and desktop. Registered suites run under `merge-check`; `prepare` builds, packages and checks the ZIP before candidate publication.

Security primitives with no dependencies (sensitive names, caller identity, journal lock, local pipe security, HTTP endpoint and proxy policy) live in the [Core security library](../Core/Security/README.md); the JSON-using Workbench control, operator, call-timing and credential-reference primitives live in the [Core protocol library](../Core/Protocol/README.md). [ProcessArguments](ProcessArguments.cs) supplies Windows argument quoting, and [LocalProcess](LocalProcess.cs) supplies process execution with output draining and bounds. [OpennessEnvironment](OpennessEnvironment.cs) reads installed-environment facts. [BundleLayout](../Core/Protocol/Locations/BundleLayout.cs), in the Core protocol library, resolves bundle roots and shared resources; its consumers decide how to report an invalid or missing root.

[NativeCallDiagnostics](NativeCallDiagnostics.cs), its [journal support](NativeCallDiagnostics.Journal.cs) and [InvocationJournal](InvocationJournal.cs) provide native-call correlation and diagnostic rows. Their existing namespaces and type names are used by instrumentation. These diagnostics are not evidence of successful real-machine acceptance.

`check-bundle-layout` checks tracked resources and delivery rules. `prepare` also checks the staged package. See [architecture and runtime layout](../../docs/standards/design.md), [validation](../../docs/manuals/validation.md) and the [real-machine ledger](../../docs/reference/real-machine-ledger.md).
