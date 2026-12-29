# Forge Host Protocol v1

Forge interop has three operations: list Templates, describe one Template, and invoke it. The host owns Firmament types, units, defaults, `Require` checks, specialization, geometry, and artifact production. Foreign clients only exchange explicit JSON and files.

Forge Host also publishes `Standard.Products.Office.Paperclip`. `describe` exposes its `PaperclipPolicy` Record fields and metric units; `invoke` accepts those fields, lowers them to a semantic WireForm Straight/Bend sequence, and emits `paperclip.step` through deterministic analytic AP242.

C# can use the direct Forge API. Python, Go, Rust, and TypeScript/Node use the process protocol:

```powershell
$forgeHost = ".\forge-host\Aetheris.Forge.Host.exe"
& $forgeHost list
& $forgeHost describe Standard.SheetMetal.ElectronicsEnclosure
python .\samples\forge-interop-x1\python\client.py $forgeHost .\samples\forge-interop-x1\request.json .\out\forge-python
go run .\samples\forge-interop-x1\go\main.go $forgeHost .\samples\forge-interop-x1\request.json .\out\forge-go
rustc .\samples\forge-interop-x1\rust\client.rs -o .\out\forge-rust.exe
.\out\forge-rust.exe $forgeHost .\samples\forge-interop-x1\request.json .\out\forge-rust
node .\samples\forge-interop-x1\typescript\client.ts $forgeHost .\samples\forge-interop-x1\request.json .\out\forge-typescript
```

These commands run from the extracted `Aetheris-win-x64` directory and require no source checkout. Repository developers can publish the same host from `Aetheris.Forge.Host`; the released NativeAOT executable above is the qualified product path.

The process command is `invoke <stable-template-id> --request - --out <directory>`. A minimal Python client can send the Protocol v1 JSON envelope directly:

```python
import json
import subprocess

host = r".\forge-host\Aetheris.Forge.Host.exe"
request = {
    "protocolVersion": 1,
    "arguments": {
        "width": "120 mm",
        "height": "40 mm",
        "depth": "80 mm",
        "thickness": "1.5 mm",
        "lidLipHeight": "8 mm",
        "insideRadius": "2 mm",
        "kFactor": 0.42,
        "reliefPolicy": "Rectangular",
    },
    "artifacts": ["StepAp242", "FlatStep", "Svg"],
}
completed = subprocess.run(
    [host, "invoke", "Standard.SheetMetal.ElectronicsEnclosure", "--request", "-", "--out", r".\out\forge-python"],
    input=json.dumps(request), text=True, capture_output=True, check=True,
)
response = json.loads(completed.stdout)
assert response["success"]
```

`describe` is the authority for argument names, categories, units, required/default state, enum cases, nested Record fields, named constraints, output kind, and artifacts. The stable ID is the invocation identity; the human-readable generic signature is descriptive metadata. Protocol callers never send Firmament source or compiler AST nodes.

For record-valued parameters, omitting the whole parameter selects its default record. A supplied record object may be partial when the parameter's default is a record of the same type: the fields it names replace those of the default and the rest keep their default values. For example, `{"P": {"wireDiameter": "1.2 mm"}}` builds the standard Paperclip with a 1.2 mm wire, the same part as the flat form `{"wireDiameter": "1.2 mm"}`. A record parameter with no default record still needs every field; a missing one fails with `firmament-template-record-missing-field`.

The shared production request is [`request.json`](../../../samples/forge-interop-x1/request.json), and the tiny clients are under [`samples/forge-interop-x1`](../../../samples/forge-interop-x1). Protocol v1 is language-neutral. The shipped NativeAOT binary and release bundle are qualified only for `win-x64`; framework-dependent tests on other operating systems establish protocol logic, not release-binary qualification.

## Use Forge from an AI agent (MCP)

`forge-host mcp` runs Forge Host as a Model Context Protocol server over stdio. It offers three tools with the same binding, units and diagnostics as the process commands:

| Tool | Arguments | Returns |
| --- | --- | --- |
| `forge_list` | none | the public templates |
| `forge_describe` | `template` | parameters, units, defaults, allowed values, record fields, constraints and artifacts |
| `forge_invoke` | `template`, `arguments`, optional `artifacts` and `outputDirectory` | the invocation result and the directory its artifacts were written to |

An agent can describe a template and then invoke it with only the values it wants to change. A failed `Require` comes back as a tool error naming the constraint and the values that failed it, for example `InteropPart.LipFits:1mm > 2mm`, and writes no files. Without `outputDirectory`, artifacts go to `forge-out/<template>/<timestamp>` under the server's working directory.

Register it with an MCP client by its executable path, for example in a client's JSON configuration:

```json
{
  "mcpServers": {
    "aetheris-forge": { "command": "C:/Aetheris-win-x64/forge-host/Aetheris.Forge.Host.exe", "args": ["mcp"] }
  }
}
```

Stdout carries only protocol messages. The server keeps no state between calls.

## Reproduce an agent's CAD operation

From a source checkout, build the optional recorder and try the [mounting plate fixture](../../../fixtures/Regression/ForgeReplay/mounting-plate-counterbore.json).

```powershell
dotnet build tools/Aetheris.Forge.Replay -c Release
$tool = "tools/Aetheris.Forge.Replay/bin/Release/net10.0/Aetheris.Forge.Replay.dll"
dotnet $tool replay fixtures/Regression/ForgeReplay/mounting-plate-counterbore.json
```

To record a real session, configure your MCP client to run `dotnet` with the absolute path to that DLL, `record` and a new local directory as its three arguments. Use a location such as `artifacts/local/plate-review`. Recording executes the real operations and writes the requested artifacts. Check the trace before sharing it. Tool arguments and diagnostics can contain proprietary data.

The recorder updates `session.json` after each supported tool call. On a refused build it tries to reproduce the same diagnostics with fewer calls and parameters. If successful it also saves `failure-NNNN.json`. Replay either file with `dotnet $tool replay <path>`.

Replay runs twice with new hosts and once with the second host reused. It substitutes temporary output folders, checks discovery responses, build receipts and generated file hashes, and verifies that refusals leave existing files intact. The fixture passes when the plate is refused for the recorded reasons. An unexpected success or different diagnostic fails replay.

Only the three Forge tools above are recorded. Chat messages, client actions, pre-existing files and the original folder layout are outside this replay. A disk or permissions failure may require separate reproduction.
