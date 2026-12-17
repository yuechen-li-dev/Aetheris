# USD B-rep layer, slice 2: a saved part

Continues [slice 1](usd-brep-layer-u1.md). `aetheris build part.firmament --usd
part.usda [--include-source]` writes, from the same build as the STEP file:

- a `Display` mesh from the viewport tessellation, with
  `aetheris:display:triangleFace` naming each triangle's kernel face;
- the exact B-rep (slice 1) and the semantic correspondence: every selector,
  role, source and addressability, as `inspect --ir brep` shows them;
- the semantic PMI and export options of the STEP the build wrote, with that
  STEP's SHA-256;
- the source and lock file when `--include-source` is given.

`aetheris build part.usda` writes the STEP again from the stored body and
inputs and checks its hash. `aetheris inspect part.usda --ir brep` prints the
stored body with the same printer as a compiled part.

## How the STEP inputs are found

`Step242ExportCapture` records the body, PMI, options and text of every
successful body export inside a scope. The saver keeps the call whose text is
the build's STEP, checks that its body has the same content hash as the runtime
body, and writes again from the decoded body and inputs before storing them.
If any step fails, the file says why in `aetheris:stepNotReproducible` instead
of claiming a reproducible STEP.

## Evidence

The 212 Canonical bodies accepted by format 1.0 were saved through the build:

| Result | Parts |
| --- | ---: |
| Saved; STEP from the `.usda` byte-identical to the build's | 196 |
| Refused by `--usd`: built by another route (sculpting and section-chain body states) | 16 |

No part saved with `stepNotReproducible`. For the 196, a build with `--usd` took
38.3 s in total and reading back plus writing STEP took 7.6 s. Medians per part:
39.5 ms and 2.0 ms. The slowest read and export, `five-axis-dome`, took 2.5 s
against an 8.0 s build.

Two problems found and fixed while measuring:

- The default display tessellation made `five-axis-dome` a 168.6 MB file, of
  which 150 MB was mesh. The saver now uses the viewport preset: 37.6 MB.
- Parsing that file took 7.9 s and then ran out of memory, because every mesh
  value was built as an object. The parser now lexes lazily and builds values
  only for the attributes a caller asks for. The B-rep reader skips the mesh.

The CLI also passed `--usd` silently to routes with their own build commands.
Those now refuse it with `usd-part-unsupported`.

Tests: `UsdPartCliTests` (build, reload, byte-identical STEP, `inspect` equality,
PMI, tampering, option misuse, route refusal) and
`BrepUsdaTests.StoredExportInputsReproduceNonDefaultOptions`.

## Verdict

Success for mechanical parts: a saved part reopens without Firmament and writes
the same STEP, with stable names. Next: using the file as a build cache when the
source hash matches, opening it in Helios, and the format additions slice 1
listed (import reports, certified intersections).

## Lane

`python3 scripts/test-lane.py affected --include-slow`: 20 projects; 19 passed.
`EditableV8.Tests.PhysicalEngineUsesInterfacePlacementAndDimensionalFits` fails
under parallel load: its gear's B-spline face exceeds the display tessellation's
wall-clock budget (about 5 s; 5296 ms measured). Commit 9474a207, before slice 1,
fails the same way under the same load (5254 ms), so the failure predates this
work. It passes when the machine is otherwise idle.
