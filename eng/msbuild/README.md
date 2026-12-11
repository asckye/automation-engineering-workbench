# Shared MSBuild properties

Status: Current · Last checked: 2026-12-09, ARCH-4E-2

The root build and package files, adapters, PlcWorker, Studio, and test projects import these settings for analysis, reproducible builds, dependency versions, and TIA features and SDK paths.

[TiaReleases.props](TiaReleases.props) is the release matrix: one row per release key with its PublicAPI folder, and per release the adapter's target framework and the exact Siemens modules with their expected identities. [TiaReleases.proj](TiaReleases.proj) is the fixed traversal that restores the single adapter project (`src/Openness/Adapters/TiaMcp.Adapter.csproj`) and the PlcWorker once per release key serially and builds those sixteen rows in parallel; `merge-check` and `prepare` call its `Restore`, `BuildAdapters` and `BuildWorkers` targets and read its rows.
