# Reference audit fixtures

- `tags-v21.xml` is copied from [the tag table exchange fixture](../../../TiaMcp.ToolPipeline.Tests/Fixtures/TableExchange/tags-v21.xml) and retains its tag, user constant and system constant rows.
- `DB_B2_Std.xml` is the V21 GlobalDB export from [the matching SimaticML fixtures](../SimaticSd/21-xml/README.md), including its start values and nested UDT fields.
- `FB_ReferenceAudit.xml` is adapted from [FB_Main.xml](../SimaticMl/21/FB_Main.xml). Its SCL network copies the `Count` tag to `DB_B2_Std.Count` and reads `DB_B2_Std.Ready` into `Busy`.
- `constant.xml` is copied from [the V21 LAD rung fixture](../LadRung/21/constant.xml). Its network reads the global user constant MAX_VALUE.
