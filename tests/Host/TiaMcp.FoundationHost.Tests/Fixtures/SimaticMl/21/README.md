# V21 cross-block audit fixtures

The source files in `bin-build/vm-samples-v21` are real TIA Portal V21 SimaticML exports of the maintainer's synthetic sample objects.
The fixtures normalize the source encoding and line endings from UTF-8 with BOM and CRLF to UTF-8 without BOM, with LF and a final newline.

| Fixture | Source export | Edits |
| --- | --- | --- |
| `OB_Main.xml` | `OB_S42_Cyclic.xml` | Original ProgramCycle header. The network retains the FB call, directed to FB_Main, and drops the FC call. |
| `OB_Cyclic.xml` | `OB_S42_Cyclic.xml` | In the OB AttributeList, changed Name from OB_S42_Cyclic to OB_Cyclic, Number from 123 to 30, and SecondaryType from ProgramCycle to CyclicInterrupt. Its network calls FB_Cyclic. |
| `OB_Unknown.xml` | `OB_S42_Cyclic.xml` | Named OB_Unknown, with SecondaryType removed. Its network calls FB_Cyclic to test exclusion of this root. |
| `FB_Main.xml` | `FB_S42_Scl.xml` | Renamed the block and replaced the SCL network with reads of DB_Shared.Value.Hi and DB_Shared.ReadOnly into local variables. |
| `FB_Cyclic.xml` | `FB_S42_Scl.xml` | Renamed the block and replaced the SCL network with a whole-Value assignment and two ValueX assignments, including a read of ReadOnly. |
| `FC_CoilA.xml`, `FC_CoilB.xml` | `FC_S42_Lad.xml` | Renamed each block, kept the first LAD network and wired its assign coil to DB_Out.Lamp. |
| `FC_Latch.xml` | `FC_S42_Lad.xml` | Renamed the block and used the two existing networks for set and reset coils on DB_Out.Latched. |

`references.golden.json` contains the full results from the base implementation at `f0e6fbbf` for both the V17 and V21 sets, keyed by release and action. `default-audit.golden.json` records the base default audit for this directory. Finding filenames are relative in this golden and `{fixture}/` stands for the absolute fixture directory inside messages.
