# SCL CASE sequences

`CaseCycle.s7dcl` adapts the declaration and SCL network layout of the [V21 SD export](../SimaticSd/21/FB_B2_Scl.s7dcl).
Its three-step cycle matches the [SimaticML fixture](../SemanticAudit/FB_CaseGood.xml). The edited fixture uses UTF-8 with LF endings.

The [step sequence demo](../../../../../templates/plc/scl-examples/FB_StepSequenceDemo.scl) supplies a reset before the CASE, an ELSE transition and a second CASE on the same variable.
