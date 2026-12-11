# Core security library

Status: Current · Last checked: 2026-12-06, master `6e107b4c`

`TiaMcp.Core.Security` (net48 and net10.0) holds the dependency-free security primitives: sensitive-name vocabulary ([SensitiveNames](SensitiveNames.cs)), caller identity ([ActorScope](ActorScope.cs)), the journal file lock ([JournalFileLock](JournalFileLock.cs)), local pipe access control ([LocalPipeSecurity](LocalPipeSecurity.cs), [OperatorPipe](OperatorPipe.cs)) and HTTP endpoint and proxy policy ([HttpEndpoint](HttpEndpoint.cs), [RemoteProxyPolicy](RemoteProxyPolicy.cs)).
[Adapters.Contracts](../../Openness/Adapters.Contracts/TiaMcp.Adapters.Contracts.csproj) references it, so every adapter and PLC worker loads it; Logic, Studio Core, the Workbench and FoundationHost reference it directly. WriteGuard and the VCI export fixture compile only a linked copy of `SensitiveNames.cs`.
The library has no project references and must stay JSON-free and Openness-free: its build rejects Siemens and JSON references, and `check-adapter-boundary` scans its sources.
