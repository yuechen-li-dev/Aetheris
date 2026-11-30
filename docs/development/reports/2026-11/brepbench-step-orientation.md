# BREPBench STEP orientation replay

The November 29 [Aetheris board](https://brepbench.org/kernel.html?k=aetheris) grades the
October 28 pin `4feb05276b93`. Its STEP classifier identifies 37 outputs as B-reps, but
its independent mass-properties grader rejects 31 as having a face whose boundaries
do not enclose a finite region on its support. These are not missing solid entities.

The downloaded [box STEP](https://brepbench.org/meshes/aetheris/primitives/box.step.gz)
matches the pinned runner's output byte for byte. Both contain a `MANIFOLD_SOLID_BREP`
and a `CLOSED_SHELL`. Face #34 has a −Z support normal but its loop winds about +Z.
Open CASCADE reads a valid 6,000 mm³ solid anyway. The stricter grader rejects the
written face. [Aetheris's November 7 change](https://github.com/yuechen-li-dev/Aetheris/commit/7072cc6f)
corrects the loop winding; the grader then measures one solid at 6,000 mm³ and 2,200 mm².

## Remaining defect and fix

On `37c4f166258d`, the four remaining “no solid” results each include a concave
cylindrical wall marked as aligned with its support normal, which points radially away
from the axis and **into** the material. Open CASCADE reads all four and measures the
expected volume and area. Flipping only the affected `ADVANCED_FACE.same_sense` fields
in diagnostic STEP copies also makes all four match under BREPBench's strict grader.

Fix the geometry binding at source, in ordinary profile extrusion and in the prismatic
section-stack side-wall planner: an arc wall aligns with its radial support only if the
arc center is on the material side. Determine this using the arc's signed sweep and
the loop's winding and role, not the outer/inner label alone. Two fixture-backed
regressions check the **written** STEP flag, including a convex-wall control.

## Independent evidence

Same 37 cases with STEP on the published board, using BREPBench `40642154f47d`'s
unmodified runner source and grading code; only the Aetheris source reference varies.

| Aetheris revision | Pass | “No solid” | Other wrong |
| --- | ---: | ---: | ---: |
| Board pin `4feb05276b93` | 5 | 31 | 1 |
| Upstream `37c4f166258d` | 31 | 4 | 2 |
| `37c4f166258d` with this fix | 35 | 0 | 2 |

The four additional passes are `fillet/l-block-inside-consumed`, `parts/shelf-bracket`,
`swept/torus-slid-through-rod`, and `swept/two-beads-slid-through-rod`. Exactly five
written face-sense flags change in those four files; the other 33 files are
byte-identical. The remaining two cases are measured as solids but fail geometric
targets: `sweep/helical-pipe` (volume and area) and `tangent/hairline-slot`
(area, 600 mm² vs 699.99999 mm²).
This is not a rerun of missing or refused cases.

To reproduce in a scratch BREPBench checkout, select the Aetheris source in the runner's
`brep-bench-aetheris.csproj`, build the runner and run
`python harness/run.py --kernel aetheris --case primitives/box`, or substitute a case
above. The CLI fixtures can also be built with `aetheris build --output` and passed
to BREPBench's `harness/mass` executable. The local replay and JSON are under
`artifacts/local/brepbench/`.

## Aetheris validation

Both new fixtures built through the CLI and BREPBench measured each as one solid.
The two concave regression assertions fail before the fix and pass after it;
the convex control passes both ways. The full Release lane reports 6,839 passed,
2 skipped and 12 failed on this workstation. Seven failures pass in focused
reruns; the five NIST snapshot failures reproduce with the same
actual SHA-256 values in a separate clean checkout of `6d6b7884`. No snapshots
were updated.
