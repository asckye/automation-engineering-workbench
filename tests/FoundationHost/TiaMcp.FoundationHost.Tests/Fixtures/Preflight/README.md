# Offline import preflight fixtures

- [FC_Add.scl](FC_Add.scl) is a copy of the [SCL function example](../../../../../reference/tool-examples/languages/FC_Add.scl).
- [FC_AddBroken.scl](FC_AddBroken.scl) adds an unclosed `IF` and an assignment using `=` to that function.
- [MCP_RC_FB.xml](MCP_RC_FB.xml) is the [V17 SimaticML FB export](../SimaticMl/17/MCP_RC_FB.xml).
- [MCP_RC_FB_Copy.xml](MCP_RC_FB_Copy.xml) renames the exported FB and keeps its original number.

The tests also use the [Temp timer export](../SemanticAudit/FB_TempTimer.xml), the [named CASE export](../SemanticAudit/FB_CaseNamed.xml)
and the same V21 UDT in [SimaticML](../SimaticSd/21-xml/UDT_B2_Point.xml) and
[SIMATIC SD text](../SimaticSd/21/UDT_B2_Point.s7dcl) with its [text resource](../SimaticSd/21/UDT_B2_Point.s7res).
They create a small test schema in a temporary directory.

The reports in `golden/` were captured from commit `0f18c56e`. We ran `EngineeringQualityAudit.Audit` on this directory and
`SimaticMl/17` with semantic rules off and on, replacing each absolute fixture directory prefix with `$FIXTURE/`.
We ran `PlcSchemaValidation.Validate` with the test's v5 schema and invariant UI culture on a v5 section missing its required
`Name` attribute and a v6 fragment with no matching schema.
To capture them again, build a console program against a `git archive 0f18c56e` copy of `src/Logic` and its dependencies
(`src/Shared`, `src/Adapters.Contracts`, `third_party/TiaGitAddIn.Core`, the build props) that calls `Audit(dir, "[]", "", 100, semantic)`
and `Validate`, replaces the prefix, and writes indented JSON with LF line endings.
`preflight-preflight.json` and `simaticml-21-preflight.json` were captured from commit `326d1fa0f`, before the library contract check,
with `Audit(dir, "[]", "", 100, preflight: true)` on this directory and `SimaticMl/21` by
`LibraryContractPreflightTests.Without_libraries_the_output_is_byte_identical` with `TIA_MCP_UPDATE_GOLDEN=1`; the test checks them after the change.
`golden/` holds only `.json` files, which the audit ignores; do not put `.xml`, `.scl`, `.s7dcl` or `.aml` files there.
