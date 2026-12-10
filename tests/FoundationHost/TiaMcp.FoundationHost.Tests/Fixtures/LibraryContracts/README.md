# Library contract preflight fixtures

`LibraryContractPreflightTests` checks calls to component-library blocks in `AuditEngineeringExports(preflight=true)`. Most cases use the real,
unedited V21 chain in [SimaticSd/21-xml](../SimaticSd/21-xml/README.md) (`OB_B2_Cyclic` -> `FB_B2_Fbd_DB` -> `FB_B2_Fbd` -> `FB_B2_Scl` ->
`FC_B2_Calc`, original export bytes) and edit temporary copies inline. The test library is `ComponentLibraryFixture` with `FB_B2_Scl.xml` and
`FC_B2_Calc.xml` added as source-derived cards and call contracts added in the test. The files here cover what that chain lacks. None is a
Siemens file; all are UTF-8 without BOM, with LF line endings.

| Fixture | Source | Edits |
| --- | --- | --- |
| `FB_SclCaller.xml` | [V17 SimaticML FB export](../SimaticMl/17/MCP_RC_FB.xml) | Renamed to `FB_SclCaller`, number 2. Interface: Inputs `a`, `b`, Outputs `Done`, `o` (Bool), Static `Rc : "MCP_RC_FB"` and `Valve : "FB_Valve2Pos"`. The SCL network is replaced by `#Rc(Start := TRUE, Run => #Done);` and `#Valve(OpenFeedback := #a, ClosedFeedback := #b, Permit := TRUE, OpenCommand => #o);` in the `Parameter`/`Token`/`Access` form of the source file. |
| `FB_FbdCaller.xml` | [V21 FBD export](../SimaticSd/21-xml/FB_B2_Fbd.xml) | Renamed to `FB_FbdCaller`, number 4223, static member `Valve : "FB_Valve2Pos"`. In network 2 the multi-instance call goes to `FB_Valve2Pos` with Parameters `OpenFeedback`, `ClosedFeedback` (`Input`, `Bool`) and `OpenCommand` (`Output`, `Bool`); `OpenFeedback` is wired from a power rail, `ClosedFeedback` from a Bool `TRUE` literal access (UId 21), `OpenCommand` to `DB_B2_Io.Lamp`. Network 1 is unchanged. |
| `FB_TextCaller.scl` | Text FB in the layout of [FB_Valve2Pos.scl](../../../../../content/templates/standards/tiamcp.basic/sources/plc/FB_Valve2Pos.scl) | Authored. Calls `FB_Valve2Pos` through the multi-instance `Valve` (both feedback pins `TRUE`, unknown pin `Bogus`, output `OpenCommand` assigned with `:=`) and through the instance DBs `DB_TextValve` and `DB_SclValve`. |
| `DB_TextValve.s7dcl` | [SIMATIC SD instance DB](../SimaticSd/21/FB_B2_Fbd_DB.s7dcl) | Header kept; declaration changed to `DATA_BLOCK DB_TextValve : FB_Valve2Pos`. |
| `DB_SclValve.scl` | External-source instance DB form of [PatStartStop.scl](../../../../../content/reference/plc-patterns/start-stop/PatStartStop.scl) | Authored `DATA_BLOCK "DB_SclValve"` with the FB on its own line; the offline parser leaves its instance type empty, so the call through it is counted as unresolved. |

Authored elements with no real export in the repository, each copied from the cited real shape:

- SCL output assignment `<Token Text="=&gt;" />` and the SCL literal
  `<Access Scope="LiteralConstant"><Constant><ConstantValue>TRUE</ConstantValue></Constant></Access>` in `FB_SclCaller.xml`: from the real V21
  export embedded in `tests/KeptCode/TiaMcp.KeptCode.Tests/SymbolQuotingReadbackTests.cs` (`RealV21Export`).
- The SCL multi-instance FB call in SimaticML in `FB_SclCaller.xml`: `CallInfo BlockType="FB" Name=…` as in the real V21
  [OB_Main.xml](../SimaticMl/21/OB_Main.xml) and `Instance Scope="LocalVariable"` as in the real [FB_B2_Fbd.xml](../SimaticSd/21-xml/FB_B2_Fbd.xml).
- The graphical Bool `LiteralConstant` access wired to a call pin (`ConstantType` `Bool`) in `FB_FbdCaller.xml`; the tests author the same
  access on a copy of `FB_B2_Fbd.xml`.
- The `<Powerrail />` wired to a data pin in `FB_FbdCaller.xml`.
