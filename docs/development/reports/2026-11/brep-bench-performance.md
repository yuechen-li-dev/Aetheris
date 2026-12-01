# brep-bench performance: where Aetheris's time goes

Date: 2026-11-30

## The board

brepbench.org runs 598 cases, one process per case. It times each kernel's own time between two pauses: after the
runner has loaded and found its case, and after it has answered. For a STEP-writing kernel, the answer is the STEP
file, with no meshing.

Aetheris at the board's commit (9600ea88) has 100 passes, 48 refusals, and 450 cases with no Aetheris source. On its
100 passes:

- median own time: 651 ms;
- fastest pass: 403 ms (a sphere; arris takes 1 ms);
- geometric-mean gap to the fastest other kernel on each case: 379×.

## Finding 1: it is cold start, not geometry

The same sources compiled in one process run in milliseconds after the first call:

| Case | First call (JIT) | Steady |
| --- | --- | --- |
| primitives/sphere | 475 ms | 5.5 ms |
| boolean/box-minus-through-cylinder | 642 ms | 3.5 ms |

The runner pauses after loading, so the first call pays for JIT-compiling the Firmament pipeline, type loading and
static initialisation inside the timed window. A trace of that first call is 68% unmanaged (runtime) time.

| Build of the runner | sphere, cold | box − cylinder, cold |
| --- | --- | --- |
| JIT (as on the board) | 475 ms | 642 ms |
| ReadyToRun | 139 ms | 357 ms |
| ReadyToRun composite, self-contained | 120 ms | 185 ms |
| **Native AOT** | **7.4 ms** | **11.8 ms** |

**Native AOT** is the fix. Under it, every one of the 148 Aetheris case sources gives byte-identical STEP text, or
the identical refusal text, to the JIT build (SHA-256 of each). Each pass, run cold in its own AOT process as the
bench does:

- median: 651 → 8.8 ms;
- total: 84.7 → 16.9 s (including the fixes below);
- gap to the fastest other kernel: 379× → 6.0× (geometric mean).

The AOT build warns about reflection-based JSON in Aetheris.Surfacing, which the compile path does not reach.

## Finding 2: a regression of mine (M5.2)

`HollowInterior.Report` ran on every build with ribs or standoffs. It used a 256² grid of point-in-polygon tests
against 360-point loops, for a report only a Mold review reads. parts/pocketed-tray spent 62% of its time there:
516 ms cold under AOT.

- The report is now lazy (`FirmamentStepExportResult.InteriorReport`) and its grid scales with the footprint's
  narrow side, capped at 4,096 cells.
- pocketed-tray: 516 → 31 ms cold.

## Finding 3: the round trip on curved bodies

Every build exports STEP and re-imports it (the shipping guarantee). On swept and curved bodies the re-import is
about half of the time:

| | re-import | of which: orientation tessellation |
| --- | --- | --- |
| torus-nearly-horn | 48% | 35% |
| circle-along-a-nearly-full-arc | 53% | 39% |

sweep/helical-pipe exports 96 Bézier patches of degree 8×8 and writes no PCURVEs. Re-import recovers every trim's
parameter curve by projection, which seeds each patch from about 9,300 evaluations (`BrepPcurveRecovery`, 57%).
At degree 8 a de Boor evaluation is about 360 point blends.

Two contained changes, each keeping output byte-identical on all 148 cases:

- **`BSplineSurfaceWithKnots.Evaluate`.** In the interior of a rectangular net, de Boor's blending factors for each
  direction are computed once per evaluation and applied to every row, and to the weighted and weight nets alike.
  The arithmetic per component is unchanged, so the result is bit-identical. Helix re-import: 1160 → 1010 ms warm.
- **`StepFaceOrientationResolver`.**
  - The sign mesh's extent includes B-spline control nets. A swept body has vertices only at its ends, so the box
    of its vertices was tiny and the coarse mesh was skipped for a display-resolution one.
  - A coarse pass that cannot decide now refines once, to the chord its own volumes and areas call for, before the
    display mesh.
  - The decision test is unchanged.
  - Helix re-import: 1052 → 833 ms warm; neutral elsewhere.

## What is left, and what the fast kernels do differently

Six times the fastest kernel on a typical case, and two orders of magnitude on the helices:

1. **No PCURVEs in the STEP.** OCCT and the Rust kernels carry each edge's parameter curve on its face; they never
   recover it by projection. Writing PCURVEs (the exporter has them for every face it builds) would remove the
   projection from re-import.
2. **Degree-8 Béziers for a swept circle.** A sweep approximated in low-degree spans with fewer patches is cheaper to
   evaluate everywhere. Evaluating by basis functions (Cox–de Boor once per direction, then a tensor sum) is about
   10× less arithmetic at degree 8, but not bit-identical to de Boor, so the goldens would move.
3. **Orientation by tessellation.** The importer re-derives each shell's orientation by meshing it. A build that
   re-imports its own export already knows the orientation; the exporter's shells could be checked against
   `same_sense` instead of measured.
4. **Prismatic parts.** Time is spread across the section-stack emitter (~34%), the STEP writer (~25%) and parsing
   (~15%). Each is allocation-heavy LINQ over small collections, which AOT does not remove.
5. **Coverage.** 450 of 598 cases have no Aetheris source. That is the board's larger gap.

## Verdict

The board's 379× is almost all .NET cold start in a process-per-case harness; a Native AOT runner removes it with
identical output. The real algorithmic gap is about 6× on typical cases and larger on swept bodies. Its cause is
recomputation the Rust kernels avoid: projection for PCURVEs, tessellation for orientation, and high-degree
evaluation.
