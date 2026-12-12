# SCL CASE sequences

`CaseCycle.s7dcl` adapts the declaration and SCL network layout of the [V21 SD export](../SimaticSd/21/FB_B2_Scl.s7dcl).
Its three-step cycle matches the [SimaticML fixture](../SemanticAudit/FB_CaseGood.xml). The edited fixture uses UTF-8 with LF endings.

The synthetic [FB_RegionJump.xml](FB_RegionJump.xml) network validates against the V21 SCL_v4 and Access_v5 schemas.
Its declaration shape (`Access Scope="Label"` containing a `Label` with a `Token Text=":"` child) awaits confirmation from a real export.

The [step sequence demo](../../../../../content/templates/plc/scl-examples/FB_StepSequenceDemo.scl) supplies a reset before the CASE, an ELSE transition and a second CASE on the same variable.
