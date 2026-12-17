# Forge Host: MCP mode and partial record arguments

**Change.**
- A record argument supplied as an object is merged over the parameter's default record, as the flattened
  single-record form already was. `{"P": {"wireDiameter": "1.2 mm"}}` now builds; before, it failed with
  `firmament-template-record-missing-field`.
- `forge-host mcp` serves the protocol as MCP over stdio (JSON-RPC 2.0, one message per line):
  `forge_list`, `forge_describe`, `forge_invoke`. Invoke goes through `ForgeTemplateInvocationRequest`,
  so binding and diagnostics are the process protocol's. A refused build is a tool error naming the
  constraint and writes no folder. Stdout is protocol only; Console.Out is redirected to stderr while serving.

**Evidence.**
- `ForgeProtocolV1Tests.PartialRecordArgumentOverridesOnlyItsFieldsOverTheDefaultRecord`: the nested partial
  and flat forms give the same specialization and STEP hash, distinct from the default paperclip.
- `ForgeMcpServerTests` (2): session handshake, tool list, method and parse errors; invoke writes
  `paperclip.step`, a `LipFits` violation returns `isError` with `firmament-template-require-failed` and no files.
- NativeAOT linux-x64 publish (42 MB) runs the same MCP session; no AOT warnings from the new file.
- Lane: `affected`, 10 projects, 0 failed.

**Verdict.** Success.
