# Host sources

Status: Current · Last checked: 2026-12-06, master `2e24e8ab`

`src/Host` holds the host executable [FoundationHost](FoundationHost), the [ToolPipeline](ToolPipeline) project and the pipeline and tool sources ToolPipeline compiles from `Pipeline` and `Tools` (ARCH-6E-2).

[TiaMcp.ToolPipeline](ToolPipeline/TiaMcp.ToolPipeline.csproj) compiles the MCP pipeline and the generic export-handle tools in [Pipeline](Pipeline) and the host tool sources in `Tools/<domain>/`. It also compiles files that stay shared with other projects: [EnvironmentDoctor](../Core/Shared/EnvironmentDoctor.cs) and [UnifiedHmiPropertyPolicy](../Core/Shared/UnifiedHmiPropertyPolicy.cs) (compiled with different symbols per project), [InvocationJournal](../Core/Shared/InvocationJournal.cs), which stays a link source because the native-call weaver pins its type name in every assembly that compiles it, and [CallJournalPayload](../Core/Shared/CallJournalPayload.cs) and [ImportDependencyPlanner](../Core/Shared/ImportDependencyPlanner.cs), whose host types differ in name or namespace from the copies in Logic.

[Tools/Hmi](Tools/Hmi) contains the Classic and Unified HMI host tools and their supporting services.

[Tools/Plc](Tools/Plc) contains the PLC host tools and their supporting services and contracts.

[Tools/Libraries](Tools/Libraries) contains the library host tools, service and contract.

[Tools/VersionControl](Tools/VersionControl) contains the version control host tools and service, including Git workflow tools.

[Tools/Hardware](Tools/Hardware) contains the hardware configuration tools and their supporting services and contracts.

[Tools/Session](Tools/Session) contains the engineering session, project lifecycle, security and reflection tools and their supporting services and contracts.

[Tools/Online](Tools/Online) contains the runtime, online data, download, PLCSIM Advanced, PLC watch and native exchange tools and their supporting services and contracts.

[Tools/Ecosystem](Tools/Ecosystem) contains the Python ecosystem bridge (`EcosystemTools.cs`, `V21EcosystemTools.cs`), the optional engineering and product port tools (CFC, DCC, SIVARC, Startdrive, Teamcenter, test suite and drive options) and their supporting services and contracts.

[Tools/Generation](Tools/Generation) contains the project generation, template, XML builder and offline suite tools and their supporting scaffolding.
