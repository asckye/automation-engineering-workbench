# Semantic audit fixtures

The four V17 SCL XML fixtures are edits of the [MCP_RC_FB export](../SimaticMl/17/MCP_RC_FB.xml).
They preserve the FB envelope, interface namespace and StructuredText token format. The integer label and assignment tokens follow
[the exported SCL CASE example](../../../../../templates/mcp-full-e2e-verify/plc/blocks/MCPVerify_FC_SCL_E2E.xml).
Each file identifies its edits in the opening comment.

The LAD fixture uses the synthetic [V21 rising-edge rung](../LadRung/21/rising.xml) and the text SCL fixture adapts the V17 FB using the
[FB_DelayPulse source example](../../../../../reference/tool-examples/languages/FB_DelayPulse.scl).
These edited fixtures exercise the offline audit. Native export and compile verification of the edited blocks is pending.
