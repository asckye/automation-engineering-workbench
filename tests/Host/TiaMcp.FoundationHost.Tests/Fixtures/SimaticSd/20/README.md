# V20 SIMATIC SD exports

From the synthetic S42_Samples_V20 project, exported on 2026-12-03 in V20.
The FC_S42_Lad declaration and resource file, Main declaration and FB_S42_Scl_DB
instance declaration were copied from `V20/sd/tool-ExportPlcBlockDocuments`.
All four files retain the original bytes, including the trailing spaces in the LAD interface.

No V20 fixture declares a local FB instance. The local declaration rule (`_.` or a quoted name marks a
user FB type) is verified against native exports only in V21. The V21 fixture declares
`SclInst : _.FB_B2_Scl`. A synthetic test covers the quoted form.
