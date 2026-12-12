# Kept-code offline checks

This project retains the original 4,854-check floor and adds 301 checks in Q2: all 292 observed version-catalog checks and the two HMI theories with four and five rows. `offline` runs once with a minimum of 5,157 passed and zero skips (6A-1 added two bundle-layout checks). Its namespaces, data and assertions remain; `offline` is retired.

The project links retained Logic, Shared, EngineHost, adapter and online-channel code. The frozen dispatcher under `tests/TestFixtures/TiaMcp.Offline.Fixtures/Oracle` supplies the offline invocation fixture and the moved catalog tests' `EngineRouter`; it is not production engine code. The HMI theories are merged into the existing KeptCode `V4HmiEquivalenceTests`, preserving its existing tests and sample helpers.

CodeDesignTests, McpLocalProcessTests, PlcEditingTests, UnifiedScriptSyntaxCheckTests, V21EcosystemTests, `ArgumentRulesCharacterization.json` and the renderer fixtures `Fixtures/PlcRender/` live in this folder (ARCH-5D-4; the retired `tests/FoundationHost/TiaMcp.Engine.Tests` folder is gone) and use the `TiaMcp.Offline.Tests` namespace (ARCH-6E-3b renamed it from `TiaMcp.Engine.Tests`). The harness screen traversal test moved to the harness folder. The other engine-only tests and their fixtures are deleted without successor tests, as decided in ADR 0022 on 2026-11-02.

Q2 evidence and the per-file retirement inventory are in `bin-build/refactor/Q2.result.md`.
