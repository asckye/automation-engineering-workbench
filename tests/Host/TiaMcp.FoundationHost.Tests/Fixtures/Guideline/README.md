# Guideline audit fixtures

All files here are authored for the `guidelineProfile=plc-core` audit tests; none is a Siemens file or contains guideline text.

- [FB_GuideXml.xml](FB_GuideXml.xml) edits the [V17 SimaticML FB export](../SimaticMl/17/MCP_RC_FB.xml): it keeps the envelope, the
  `Interface/v5` namespace and the `StructuredText/v3` tokens, renames the block, sets `MemoryLayout` to `Standard`, adds the Inputs
  `cfg` (a PLC data type), `samples` and `flags` (arrays) and the Output `msg` (`String`), and appends the statement `#Run := %I0.3;`
  as an `Address` access. It keeps the two `MCP_RC_DB` accesses.
- [FB_Sequence.scl](FB_Sequence.scl), [FB_Axis.scl](FB_Axis.scl), [FC_Organizer.scl](FC_Organizer.scl), [DB_Line.scl](DB_Line.scl) and
  [OB_Main.scl](OB_Main.scl) are text SCL sources in the layout of the
  [FB_DelayPulse source example](../../../../../content/reference/tool-examples/languages/FB_DelayPulse.scl). Each file states its purpose in
  its opening comment. `FB_Axis.scl` is the clean control and produces no guideline finding.

The tests also copy the [V17 SimaticML FB export](../SimaticMl/17/MCP_RC_FB.xml), the [LAD Temp edge export](../SemanticAudit/FB_TempEdge.xml)
and the [FB_DelayPulse source example](../../../../../content/reference/tool-examples/languages/FB_DelayPulse.scl) into a temporary directory.
