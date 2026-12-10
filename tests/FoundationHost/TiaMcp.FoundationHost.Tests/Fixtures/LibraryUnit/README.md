# Library-unit fixtures

All files here are authored for the reusable-block extractor and the `guidelineProfile=library-unit` audit tests; none is a Siemens
file or contains guideline text.

- [UDT_CylinderCfg.xml](UDT_CylinderCfg.xml) follows the [V21 SimaticML PLC data type export](../SimaticSd/21-xml/UDT_B2_Point.xml)
  with a shortened `DocumentInfo`; its member `limits` uses the nested PLC data type `UDT_CylinderLimits`.
- [UDT_CylinderLimits.udt](UDT_CylinderLimits.udt) is a text PLC data type source (`TYPE ... END_TYPE`).
- [FB_Cylinder.scl](FB_Cylinder.scl), [FC_ValveOut.scl](FC_ValveOut.scl), [FB_LineReader.scl](FB_LineReader.scl),
  [FB_Station.scl](FB_Station.scl) and [FB_Feeder.scl](FB_Feeder.scl) are text SCL sources in the layout of the
  [FB_DelayPulse source example](../../../../../content/reference/tool-examples/languages/FB_DelayPulse.scl). Each file states its purpose in
  its opening comment: a pure candidate with a nested PLC data type and a system timer, an FC writing `%Q0.0`, an FB reading
  `"DB_Global".x`, a near candidate calling the impure FC, and a block whose callee and PLC data type are not exported.
- [Couplings/](Couplings/) holds coupling cases that the tests copy one at a time.
  [FB_Conveyor.xml](Couplings/FB_Conveyor.xml) edits the [V21 SimaticML OB export](../SimaticMl/21/OB_Main.xml) into an FB: it keeps the
  envelope, the `Interface/v5` and `StructuredText/v4` namespaces and the call of `FB_Main` through the global instance DB `FB_Main_DB`,
  shortens `DocumentInfo` and passes the Input `start` instead of a global DB member.
  [FB_Motor.scl](Couplings/FB_Motor.scl) writes the whole global PLC tag `"Motor_Run"`, and [FB_Remote.scl](Couplings/FB_Remote.scl)
  calls and reads the unexported global instance DB `"IDB_Remote"`.
