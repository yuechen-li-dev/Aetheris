# CLI reference

Primary public commands:

Commands use `aetheris` unless a separate executable is shown. The optional `aetheris-3dm` tool includes native Rhino3dm; [installation and source usage](3dm-recovery.md).

| Command | Purpose |
|---|---|
| `lock <root> [--exchange job]... [--update] [--json]` | Pin project dependencies and [qualify translated CAD parts](cad-interop.md) |
| `interop <query> [operands] [--json]` | [Open CASCADE measurements](cad-interop.md#query-from-an-agent) on STEP files and locked Inventory parts |
| `exchange out` | Send [a part](cad-interop.md#send-a-part-to-solidworks-or-fusion) or [a placed assembly](cad-interop.md#send-an-assembly-to-solidworks-or-fusion) to SOLIDWORKS or Fusion. Use [`--mates`](cad-interop.md#transfer-native-mates) for a mechanism or [`--planetary CARRIER`](cad-interop.md#drive-a-planetary-stage) for a fixed-ring stage |
| `exchange out revit` | [Send one part, or every named part of a Template, to Revit as one family](cad-interop.md#send-a-family-to-revit) |
| `exchange prepare`, `exchange convert`, `exchange qualify` | [Stage native files, create pinned Firmament parts or independently check a translated job](cad-interop.md#convert-a-supplier-job-without-freecad) |
| `validate <file> [--json]` | Check admission; generic mechanical validation includes in-memory geometry preflight |
| `frontend-shadow <file> [--json] [--ast] [--validate] [--benchmark]` | Developer-only original-source structural evidence and bounded production comparison |
| `build <file> [--output path] [--json]` | Materialize and export exact STEP AP242 |
| `dxf <drawing.dxf> --thickness <length> [--out part.firmament] [--json]` | Write a [dimensioned plan view](../firmament/dxf.md#a-dimensioned-drawing-as-a-part) as a parametric part |
| `inspect <firmament-or-step> [--json]` | Inspect source semantics or route STEP to analysis |
| `inspect <file.firmament> --ir <feature,stack,brep\|all>` | Print the stages between source and STEP as text |
| `build <file.firmament> --usd <part.usda> [--include-source]` | Also save the part as OpenUSD with its exact B-rep |
| `build <part.usda> [--output <part.step>]` | Write the STEP of a saved part without recompiling it |
| `aetheris-3dm inspect <file.3dm> [--json]` | Inventory Rhino/OpenNURBS metadata, units, BRep topology, and unsupported objects |
| `aetheris-3dm recover <file.3dm> [--body N [--edge N\|--face N]] [--json]` | Measure provisional analytic/non-rational recovery candidates; see [3DM recovery evidence](3dm-recovery.md) |
| `aetheris-partdown export <file.part> --shapekit <command>` | Export a Partdown part and its face names with a ShapeKit command you supply; see [Partdown parts](partdown.md) |
| `analyze <step> [--json]` | Reinspect topology, surfaces, bounds, manifold state, and PMI |
| `analyze section <step> ((--xy\|--xz\|--yz) --offset value\|--origin x,y,z --normal x,y,z) [--out section.svg] [--json]` | Extract trim-aware analytic section loops in a principal or arbitrary plane and optionally render deterministic SVG evidence |
| `analyze compound <step> [--json]` | Inspect each disconnected rigid root and report exact or estimated volumes in mm³ |
| `analyze compare <reference.step> <candidate.step> [--shape [--shape-resolution N]] [--json]` | Compare two parts: bounds, counts and surface families; with `--shape`, also which analytic surfaces each side lacks and where material differs |
| `view <file>` | Open in bundled Cadmata |
| `fea <file> --out-dir dir [--json]` | Compile and solve the bounded linear-elastic analysis, or find [the tones of a part](../firmament/vibration.md) and write its sound |
| `check <step\|firmament> [--process list] [--shop shop.firmament] [--json]` | [Check a part](../manufacturing-check.md) against machining, sheet metal, molding and additive limits |
| `dfm build <review.firmament> [--out deck.pptx] [--pdf deck.pdf] [--json]`, `dfm read <deck.pptx> --review <review.firmament> [--from "Name, Company"] [--received date] [--write] [--json]` | [DFM review](../firmament/dfm-review.md) of a molded part as a PowerPoint deck, and the answers read back from it |
| `diff <before> <after> [--tolerance mm] [--exit-code] [--json]` | [Compare two revisions](../compare-revisions.md) by holes, faces, datums and tolerances |
| `mcp [--root folder]` | [Serve these commands to an AI agent](../mcp.md) |
| `sheetmetal ...` | Inspect, recognize, recover, compare, or flatten Sheet Metal |
| `sculpture build <source> ...` | Build the bounded non-manufacturing Sol 1 AP242 artwork, evidence, and SVG preview |
| `section-chain <build\|inspect\|validate> <file.firmament\|flagship\|twist\|two-profile> ...` | Lower authored SectionChain, `Loft`, or `Loft<Hollow>` into SectionChain IR and report frames, spans, correspondence, pcurves, conservative intersection qualification, STEP, and reimport evidence |
| `wireframe <model.step> [--out preview.svg] [--view iso\|front\|top\|right] [--density N] [--json]` | Render deterministic exact-edge and trim-clipped surface-isoline SVG evidence |
| `asm ...` | Inspect/execute/import/export assemblies; `asm check --contacts` finds parts that touch; `asm cutlist` prints the [members to saw and weld](../firmament/structural.md#cut-list); `asm parts` lists [every part with its mass](../standard-library/parts.md#parts-list); `asm route` [finds a way for a pipe](../firmament/piping.md#find-a-route) and writes its corners |

Generic mechanical `validate` now runs the existing engineering compilation in memory, including selection binding, capability checks and geometry/STEP preflight. It writes no output file. Its report includes `validationLevel` (`Built`, `BuildRejected`, or `ParsedNotBuilt`) and developer-only `parserRoute` metadata. `--explain` prints the route, admission level and available instance counts. `--parse-only` explicitly requests static analysis and reports `parsed-not-built` on success. Drawing, Analysis, Mold, Sculpting, Plateau and Piping currently lack that separate static admission path: they reject this option with `firmament-validation-option-unsupported` and `NotValidated`, rather than silently materializing geometry. Structural and Garment reuse their existing static analyzers. External `--forge-pack` validation is also labelled `parsed-not-built`: those descriptor providers are not installed into normal build. Domain-specific validators retain their separate scope; inspect their reports. This is not a promise that unchanged source can never encounter a later environment or kernel failure.

Mechanical Model and material-bearing Struct documents now use the unified lexer/AST admission path (`UnifiedMechanical`). The ignored Compose Fillet, erased Rect2 field and unused Slot2 route-perturbation cases are repaired. Profile/Compose build execution consumes admitted engineering inputs. Other dedicated domains retain their existing owners; see the [production migration qualification](../../development/reports/2026-10/FIRMAMENT-MECHANICAL-FRONTEND-MIGRATION.md) for its scope and evidence.

`validate file.firmament --shadow --explain --json` opts into the developer
envelope: `shadow` contains original-source syntax status, AST summary, original
diagnostics and a bounded comparison against the generic production projection;
`productionValidation` contains the ordinary validation command's unchanged
report. `Parsed` means `StructuralOnlyUnbound`, not engineering validity. The
comparison explicitly reports unqualified declarations and fields. `--ast` adds
the detailed source tree and trivia only when requested. `frontend-shadow`
without `--validate` collects syntax/projection evidence without geometry.

`frontend-shadow --corpus fixtures` writes JSON and Markdown under ignored
`artifacts/local/frontend-x1/corpus` by default. It includes invalid, legacy and
speculative sources; exit zero means collection completed, while `qualified:
false` remains explicit. Per-file exit one means structural rejection or, with
`--validate`, production rejection. Normal mechanical compilation uses the same syntax parser through its production
AST binder; the developer comparison does not control admission. `--benchmark` measures twenty warm structural parses and current
thread allocations, excluding file IO, production parsing, comparison and geometry.

Run `aetheris <command> --help` for exact options. JSON is a public automation surface, but its root is command-specific: process exit status is authoritative, `validate` reports `firmamentV2Validation.status`, and materializing/analysis commands report `success` where documented. Diagnostics are structured; artifact paths are explicit; wireframe reports trim/pcurve coverage and a deterministic SVG hash; Sheet Metal reports regions, bends, and lowered features separately; FEA reports requested/result artifacts; sculpting builds report every `BodyState`, `GeometricDelta`, validation evidence, surface-family inventory, and the sibling `.delta.json` path; other builds report emitted features and PMI export evidence. Counts describe semantic items at the stated layer, not arbitrary STEP entity counts.

Generic STEP analysis reports analytic placement and size information where it is present: planes include origin and normal; bounded cylinders and cones include axis, axial extent, and circular-boundary angular extent; spheres include center and radius; and circles include center, axis, radius, sweep, orientation, and their actual trimmed endpoints. Circular-edge bounds and section output are computed from those trims rather than from the supporting full circle. `analyze section` returns normalized closed loops with deterministic orientation and nesting metadata; `--out` is intended as compact geometry evidence, not a substitute for the JSON record.

`analyze compare --shape` is for checking a reconstruction against an original. Faces are grouped by their analytic surface (plane normal and offset, cylinder axis and radius, cone apex and half-angle, sphere, torus), so a candidate that splits or merges faces differently still matches. The report lists each surface the candidate is missing and each one it adds, with the original's face ids and bounds. For example, a missing `cylinder r=10 axis=(0, 1, 0) through (30, 0, -25)` is a horizontal hole the candidate does not have. Material is compared by casting parallel Z rays through both tessellations on a grid (`--shape-resolution` cells along the longer side, default 400). The report gives each side's volume, the volume only the reference has and the volume only the candidate has, intersection over union, and the connected regions of difference with their bounds. These volumes are approximate to the display tessellation. Single-cell slivers along curved walls, where the two tessellations' chords disagree, are counted but not listed. Spline surfaces are compared by count only.

## Read the stages between source and STEP

`aetheris inspect part.firmament --ir all` prints three stages of a part as
plain text. Use it to see what the compiler built from your source, to compare
two versions of a part, or to find the selector for a face.

- `feature`: the composition the compiler bound, including parts written as a
  `Box` with `Modify` holes. Each operation shows its intent, profile, Z range
  and feature identity.
- `stack`: the section stack. Each slab lists its 2D regions and the holes
  removed from them. The exact volume is computed at this stage.
- `brep`: surfaces, curves, vertices, edges with trim ranges, and faces with
  their loops. A comment after a face, loop or edge gives its selector and
  role, for example `# face(Mount.Wall) (HoleWallFace)`.

For [inspection-block](../../../fixtures/Canonical/Integration/inspection-block.firmament),
the stack reports a volume of 28460.707993412 mm³ and the B-rep has 7 faces,
15 edges and 10 vertices.

Parts built without a section stack, such as revolves and region compositions,
say so and print only the B-rep. Combine levels with commas, for example
`--ir stack,brep`. The text is for reading and diffing, and its layout can
change. Use `--json` reports for automation and `aetheris analyze` for STEP files.

## Save a part as OpenUSD

`aetheris build part.firmament --usd part.usda` writes the usual STEP file and
an OpenUSD layer of the same build. Any USD tool opens it as a part with a
display mesh. Aetheris also stores, in the same file:

- the exact B-rep: topology, analytic and spline geometry, trims and pcurves;
- the selector and role of every face, loop and edge, as shown by
  `inspect --ir brep`;
- the semantic PMI and options its STEP export used, with the STEP file's
  SHA-256;
- with `--include-source`, the Firmament source and its lock file.

`aetheris build part.usda --output part.step` writes that STEP from the stored
B-rep. The text is identical to the original build's, and the command checks
the hash. `aetheris inspect part.usda --ir brep` prints the stored body.

For example, [inspection-block](../../../fixtures/Canonical/Integration/inspection-block.firmament)
saves as a 23 KB layer with 7 faces and 31 semantic entries, and its STEP
regenerates byte for byte.

Rules and limits:

- USDA (text) only. A binary `.usdc` file is refused with
  `usd-binary-unsupported`.
- A changed B-rep is refused with `usd-brep-content-mismatch`. A changed display
  mesh does not affect the B-rep.
- Files have their own format version. A newer kernel reads every file of the
  same major version, and a kernel update does not invalidate a saved part.
- Bodies imported from STEP with their import reports, bodies with certified
  cylinder intersection curves, and STEP exports carrying imported PMI are
  refused with `usd-brep-unsupported`.
- `--usd` applies to parts built by the mechanical route. Sculpting, sheet metal,
  section chains, molds, assemblies, drawings, analyses and CNC jobs are refused
  with `usd-part-unsupported`, as are routes that keep no in-memory body.
- When the build's STEP cannot be regenerated from the stored body, the file
  says so in `aetheris:stepNotReproducible`, and `build part.usda` refuses with
  `usd-step-not-reproducible`.
- Without the source, a saved part cannot be edited or recompiled.

## Part mesh exports

```sh
aetheris mesh part.step --format stl --output artifacts/local/part.stl --json
aetheris mesh part.step --out artifacts/local/part.3mf
```

Without `--format` the output's extension decides: `.stl`, `.3mf`, `.obj` or `.glb`.
3MF states its unit, millimetres, which STL cannot, and keeps shared vertices. It
holds one part and no print settings or colors.

STL export checks paired opposite-direction edge uses, connectedness, nondegenerate
triangles and positive signed volume. It repeats those checks after converting to
STL's float32 coordinates and merging equal stored positions. Precision collapse
rejects before replacing the destination file. Build nearer the coordinate origin
or use a representation retaining greater coordinate precision if float32 cannot
preserve the part's detail.

JSON includes `orientationConflictEdgeCount`, `consistentlyOriented`,
`outwardOriented` and `meshSignedVolumeMm3`. The volume describes the stored
triangle approximation, not the exact engineering part. `maxChordalDeviation`
describes shared boundary sampling; it is not a bound on volume error. `watertight` reports the
mesh checks above; it does not prove freedom from self-intersection or fidelity
to a nominal design. OBJ reports the same directed-edge diagnostics while
retaining the structured polygon representation.

## Assembly display meshes

An AP242 part can be exported with its existing semantic PMI as GLB callouts:

```sh
aetheris mesh part.step --format glb --output artifacts/local/part.glb --json
```

Geometry and callouts use millimetres. Imported-part meshing has a bounded
30-second batch budget, separate from the interactive viewport's five-second
default. A meshing timeout rejects the export before writing the GLB.

For a standalone BRep part, use
`aetheris mesh part.firmament --format display-json --output artifacts/local/part.display.json --step-output artifacts/local/part.step --json`.
This exports the shared display schema in millimetres with one definition and
one identity-frame occurrence. The optional `--step-output` writes the exact
body from the same compilation. Compilation and tessellation finish before
either output is written; filesystem write errors may still leave one output.
This is the transport used by [Aetheris CAD for Blender](../blender.md).

`aetheris mesh <assembly.firmament|assembly.firmasm> --format assembly-json --output <file.mesh.json> --json` exports shared local definition meshes and stable world-space occurrences. Failed geometry is not omitted. The default destination is `artifacts/local/mesh/<name>.mesh.json`. See [editable mechanisms](../firmament/editable-mechanisms.md) for the schema and a working consumer.

## Generate engineering drawings

`aetheris drawing generate <part.firmament|model.step> --out-dir <directory> --json` creates PDF, SVG, DXF, editable PPTX, a Markdown copy, Drawing IR and validation evidence. A part outside the complete planner gets [sheets dimensioned from its model](../drawings.md#sheets-from-any-step-model); `--complete-only` refuses it instead. `--linear-tolerance`, `--angular-tolerance` and `--material` are explicit drawing requirements. `--reference-only` emits clearly incomplete visualization. See [drawing generation](../drawings.md) for admission, reconstruction qualification and manufacturing limits. Use `drawing compile` for authored drawings and assembly BOMs.
