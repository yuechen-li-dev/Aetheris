# Use Aetheris from an AI agent (MCP)

`aetheris mcp` serves the command line to an AI agent over the Model Context
Protocol, on standard input and output. Add it to the agent's configuration:

```json
{
  "mcpServers": {
    "aetheris": { "command": "aetheris", "args": ["mcp", "--root", "/path/to/your/parts"] }
  }
}
```

| Tool | Use |
|---|---|
| `part_drawing` | Draw a part. The answer is the drawing's tables as text; PDF, SVG, DXF and PowerPoint go to a folder |
| `part_check` | [Check a part](manufacturing-check.md) against process or shop limits |
| `part_diff` | [Compare two revisions](compare-revisions.md) |
| `part_analyze` | Surfaces, extents, units and PMI of a STEP file |
| `part_editable_features` | What can be edited in place in a supplier's STEP |
| `part_mesh` | Write 3MF, STL or OBJ |
| `source_validate`, `source_build` | Check and build Firmament |
| `aetheris_help`, `aetheris_run` | Every other command |

Answers are text and tables. An agent reads a hole's size, position and limits
from a row instead of following leader lines in a picture.

Commands run in `--root`, the current folder by default, and paths outside it are
refused unless the server starts with `--allow-outside-root`. This guards against
slips. It is not a sandbox: source files can name other files, so give an agent you
do not trust its own machine or container. Commands that open a window are refused.
A command stops after ten minutes; change that with `--timeout <seconds>`. An answer
too long for the agent is saved under `artifacts/local/mcp` and its beginning
returned.
