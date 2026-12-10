# Semantic audit fixtures

The four V17 SCL XML fixtures are edits of the [MCP_RC_FB export](../SimaticMl/17/MCP_RC_FB.xml).
They preserve the FB envelope, interface namespace and StructuredText token format. The integer label and assignment tokens follow
[the exported SCL CASE example](../../../../../content/templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_SCL_E2E.xml).
Each file identifies its edits in the opening comment.

The LAD fixture uses the synthetic [V21 rising-edge rung](../LadRung/21/rising.xml) and the text SCL fixture adapts the V17 FB using the
[FB_DelayPulse source example](../../../../../content/reference/tool-examples/languages/FB_DelayPulse.scl).
These edited fixtures exercise the offline audit. Native export and compile verification of the edited blocks is pending.

[The default audit golden](default-audit.golden.json) was captured by building and running the audit and parser from commit
`5d808840` on [SimaticMl/17](../SimaticMl/17/) and this SemanticAudit directory.
Both calls used `Audit(directory, "[]", "", 100)`. Each finding stores its file path relative to the audited directory.
The test restores the runtime directory prefix and compares the entire serialized report for both an omitted and an explicit false option.
