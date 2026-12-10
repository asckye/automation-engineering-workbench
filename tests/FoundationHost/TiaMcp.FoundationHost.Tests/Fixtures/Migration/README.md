# Migration fixtures

The STL and SCL sources were authored from documented STEP 7/TIA source syntax. Native STL exports from STEP 7 and TIA are pending.
The three valve STL files exercise international, German and mixed mnemonics. The SCL rewrite changes the type of `Count` deliberately.
`Multi.awl` contains a type, a data block and a function. `Call.awl` includes a parameterized function-block call.
`MCP_E2E_Tags.xml` is an unmodified copy of the [V21 tag-table export](../../../../../content/templates/mcp-full-e2e-verify/import/MCP_E2E_Tags.xml).
The JavaScript files are authored examples of Classic leftovers and a clean Unified script.
