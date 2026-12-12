# Real-format causal trace parity

These results were captured on the unchanged parser at 063689ecab7bee9645c0da7eabf6d4a12c597c49.
Each JSON file contains the ordered results of `AnalyzeXmlFileForTest` for the distinct symbol paths in one real-format XML fixture.
Files without symbolic operands use the probe tag `Probe`.

The source groups are the import-tested MCP templates, staged VerifiedImport inputs, LadRung candidates across eight releases,
and the TableExchange tag table. Each group retains its source filenames and release directories.
The test copies the source XML to a temporary folder before running the parser. Compare the UTF-8 JSON bytes with
`PlcNetworkAccessTests.Real_format_causal_trace_matches_the_original_parser_byte_for_byte`.
