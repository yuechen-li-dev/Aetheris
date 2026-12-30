# Large assemblies in Aetheris and Helios

**L3 update.** The [real STEP results](../reports/2026-12/large-assembly-step.md) separate inspection performance from editable project admission. [L3b](../reports/2026-12/large-assembly-step-inspection.md) measures the progressive browser viewer. [L3c](../reports/2026-12/large-assembly-workers.md) covers parallel definitions, work stealing and interactive priority. [L3d](../reports/2026-12/large-assembly-face-visibility.md) measures per-face work and scheduling from opaque depth. [L3e](../reports/2026-12/large-assembly-face-packets.md) measures the cost of distributing one imported solid across browser workers. [L3f](../reports/2026-12/large-assembly-step-profile.md) profiles the import and mesh stages on the same assemblies. [L3g](../reports/2026-12/large-assembly-shell-orientation.md) checkpoints shell orientation, equivalent STEP definitions and the experimental screw flank recovery probe.

**L0 and L1 measured.** See the [post-merge baseline](../reports/2026-12/large-assembly-baseline.md) for actual coverage, timings and the first limits. The rest of this document preserves the proposed workload and acceptance goals.

## The demo we want to earn

Open a factory conveyor line, orbit the whole line with edges on, then zoom into one roller. Pick a bolt, isolate its station and move the station. Change one roller independently, then change its shared design across the line. Undo, deliberately cause a collision and recover. The user should be able to keep working throughout, and the model must say which revision has actually passed validation.

Start with **1,000 bodies**. The first serious target is **10,000**. Find the first size where a particular action becomes unpleasant or fails. Report that action and its cause alongside the largest file that opened.

## A repeatable machine

Generate a keyed Firmament assembly from an independent placement manifest. Use a module of eight roller stations with two side rails and two end ties. Each station has one roller tube, one shaft, two simplified bearings, two bearing blocks, two collars and four bolts. That gives **4 + 8 × 12 = 100 body occurrences per module**. Bearings and bolts start as single solids. No cosmetic threads. Keep a tiny, hand-checkable module for authoring and identity tests.

| Modules | Bodies | Purpose |
| ---: | ---: | --- |
| 1 | 100 | Check every transform, count and named selection |
| 10 | 1,000 | Establish the complete edit and review workflow |
| 100 | 10,000 | First interactive target, arranged as ten lines of ten modules |
| 300 / 1,000 | 30,000 / 100,000 | Opt-in capacity probes after the preceding size fits |

Count leaves with geometry separately from hierarchy nodes, semantic definitions, distinct geometry revisions, mesh buffers and actual draws. Count both stored triangles and triangles across occurrences. One shared bolt definition at 10,000 bodies should have **3,200 distinct placements**. A single-occurrence variant should leave 3,199 using the original. This is a useful correctness test even if the two look identical from across the room.

Use stable site keys, explicit dimensions and a versioned deterministic recipe. Generate linear rows and compact arrays from the same modules. Follow the [finite pattern rules](../../public/firmament/assembly-authoring-foundation.md#keyed-finite-patterns). Start with a named subassembly and explicit placements, using keyed patterns only where legal. Respect the 1,024 keys per pattern and 4,096 expanded keys per source limits. No nested patterns. Record any real admission limit as a result. A synthetic display packet cannot stand in for a successful assembly compile.

## Controls that separate the costs

Run the shared module and box controls first. Add the other rows individually at a fixed body count. Avoid an exhaustive cross product.

| Change one thing | What we learn |
| --- | --- |
| Separated boxes on the same sites, then one known overlapping pair | Measure broad-phase work and check that the expected two IDs are reported. Include a touching pair as a negative control. |
| One repeated simple shape versus many real dimensional variants | Separate placement cost from definition creation. Sweep 64, 255, 256, 257 and 512 distinct definitions at 1,000 occurrences. Track evictions on a repeat and a one-definition edit. |
| Flat placements versus the same poses grouped by line, module and station | Expose hierarchy, path lookup, selection and tree-rendering costs without changing geometry. |
| Rigid placements versus solved connections on a small moving subset | Separate constraint propagation from drawing. Keep the same final transforms. |
| Simplified bolts versus detailed heads and drilled, rounded blocks | Vary face, edge and triangle counts independently of occurrence count. Include a small pin beside a long rail for precision and picking. |
| All visible versus one station filling the view, then isolated | Separate screen coverage from scene traversal. Record visible and submitted counts. Test a view with many overlapping candidates. |
| Firmament versus a repeated-component AP242 round trip | Check preservation of sharing, units, transforms and names. Use a smaller tier first and report import limits independently. |

## Three measurements of the same scene

1. **Native kernel.** Reuse the phase tracing and serial/parallel equivalence checks in [the planetary driver](../../../scripts/measure-planetary-assembly.cs). Give the generator its own edit script. Time parse and expansion, definition work, placement and metrics, mate residuals, interference, mesh preparation and export. Record allocations, peak process memory, candidate pairs, exact tests and how many bodies the checker could evaluate.
2. **Display replay.** Hold the compiled packet fixed and replay it through the merged Telos adapter. Record conversion, edge expansion, uploads, draw submissions, first frame, frame intervals, pick time and released resources. Split shaded solids from shaded with edges. Track mesh and field paths separately. A GPU queue fence belongs at timing boundaries only. Label queue completion separately from visible presentation.
3. **Helios.** Time the production WASM editor from Open through first visible geometry, first correct pick, and completed checks. Capture worker payload bytes, transfer, scene update, tree and inspector work, long tasks and input-to-highlight latency. Use the same camera and picks in Desktop and the WebGL fallback when supported. Verify the backend actually used. Report unsupported paths explicitly.

Extend `scripts/benchmark-planetary.mjs` in HeliosCAD after the merge. Keep the planetary example as a small regression control. Its shaded timing deliberately excludes edges. Always include the default editor presentation in the new benchmark.

## Replay and acceptance

- Pin viewport, pixel ratio, quality settings, edge mode, camera poses, input timestamps, hardware, driver, runtime, power mode, thread count and build flags. Record source and manifest hashes. Separate application startup, first document in a fresh process, a new document in a warm app and same-session edits.
- Start with three fresh opens and nine warm repeats. Publish each cold sample and medians. Use a fixed 20-second orbit and at least 100 scripted picks for p95 latency. Report the worst stall and missed or incorrect picks. Keep traces, raw samples and generated models under `artifacts/local/large-assembly/`. Run diagnostic readbacks outside timed intervals.
- Repeat an unchanged build, a placement-only edit, an independent edit, a shared edit and an invalid edit followed by undo. Compare each valid result with a fresh compile. Check counts, transforms, material overrides, bounds, hierarchy paths, selected occurrence and topology, and the collision verdict. Record reuse separately from correctness. A stale last-good model must never be credited as a completed edit.
- Derive target rays from the recipe before calling the picker. Include an exposed face, an edge against a distant rail, a bolt behind another bolt, an empty ray and a target hidden by isolation. Repeat after a move. Keep several selections under a shared definition to catch highlights leaking to sibling copies.
- Measure 20 open, isolate, restore and close cycles at the largest comfortable size. Track retained managed and JS memory, WASM high-water mark and live GPU resources separately. Stop escalating on a crash, device loss, timeout or the agreed host memory budget. Preserve the failing recipe and last completed phase.
- Proposed interaction goals at 10,000 bodies on a named reference machine are p95 frame intervals under 33 ms with edges, p95 click-to-correct-highlight under 100 ms and visible feedback to a placement edit under 200 ms. Report time to full validation separately. Calibrate opening and memory budgets from the first run. No wall-clock CI gate on shared runners.

## Where to look first

These are hypotheses from the pre-merge source. Recheck them on the measured revision.

| Observation | Deciding measurement | Candidate response |
| --- | --- | --- |
| [Placement](../../../Aetheris.Kernel.Firmament/Assembly/AssemblyM1Execution.cs) transforms a body and measures it per occurrence. [Display export](../../../Aetheris.Kernel.Firmament/Assembly/AssemblyDisplayMeshExporter.cs) already separates definitions from occurrences. | Placed bytes and time per copy with a fixed definition count | Retain local geometry and transforms longer. Materialize exact world bodies on demand for consumers that require them. |
| [Solid interference](../../../Aetheris.Kernel.Core/Brep/Verification/BrepSolidInterference.cs) visits pairs of supported convex planar solids before bounding-box rejection. Ten thousand supported boxes imply 49,995,000 possible pairs. Curved bodies can be excluded from this check. | Pairs visited versus candidates and proven hits as spacing changes | Compare sweep-and-prune or a bounds hierarchy against the existing pair scan. Preserve tolerance, deterministic order and unsupported coverage. |
| [The session](../../../Aetheris.Kernel.Firmament/Assembly/FirmamentCompilationSession.cs) defaults to 256 cached definitions. | Rebuild count on both sides of 256, retained bytes and eviction order | Test a working-set policy before increasing capacity. |
| Helios looks up occurrence materials during mesh mapping. [The adapter](../../../Aetheris.Web.Runtime/telos/src/adapters.ts) expands edge points for each occurrence. [The host](../../../Aetheris.Web.Runtime/telos/src/host.ts) submits individual indexed mesh draws. | CPU samples on selection, edge allocation, draw count and visible fraction after Claude's merge | Index IDs, share edge buffers, batch compatible instances or cull by bounds only where the trace warrants it. Preserve per-occurrence selection and overrides. |

## Order of work after the merge

1. **L0** — Freeze revisions, build the 100-body manifest and prove the box collision, tangent, shared edit and independent edit controls.
2. **L1** — Run 100, 1,000 and 10,000 bodies through native compilation, packet replay and Helios. Publish a per-action timing breakdown and the first observed limit.
3. **L2** — Fix the largest measured cost for the failing action. Replay identical inputs before and after, including neighboring sizes and the planetary control. Keep deterministic correctness checks in CI.
4. **L3** — Try denser detail, motion, AP242 and larger tiers. Confirm the improvement on one real production-like assembly before treating a synthetic result as a product claim.
