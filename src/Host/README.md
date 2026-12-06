# Host sources

Status: Current · Last checked: 2026-12-06, master `ed0e793a`

[TiaMcp.ToolPipeline](../ToolPipeline/TiaMcp.ToolPipeline.csproj) compiles the MCP pipeline and the generic export-handle tools in [Pipeline](Pipeline) and host tool sources as they move into `Tools/<domain>/`.

[Tools/Hmi](Tools/Hmi) contains the Classic and Unified HMI host tools and their supporting services.

[Tools/Plc](Tools/Plc) contains the PLC host tools and their supporting services and contracts.

[Tools/Libraries](Tools/Libraries) contains the library host tools, service and contract.

[Tools/VersionControl](Tools/VersionControl) contains the version control host tools and service, including Git workflow tools.
