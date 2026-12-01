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

## Follow-up: the helix tube and PCURVEs on spline faces

### The helix tube

A wire along a single helix was 8 spans per turn × 4 quadrants of degree-8 Bézier patches. For 3 turns that was 96
faces and 196 edges with 9×9 nets, and its STEP carried no PCURVEs. It is now its normal section carried by the
helix's screw motion, S(u, v) = M(u)(C(v)):

- **Along the wire (u):** a C1 cubic spline (interior knots doubled) of the screw's affine maps. At every knot it is
  the exact screw. Within a span the rotation uses the best cubic for a circular arc (handles of 4/3·tan(h/4) of the
  span's turn h), and the rise the same blend. Measured on the bench's coil (R 10, r 1, pitch 5), distance to the
  true tube:

  | spans per turn | exact-derivative handles | best-arc handles |
  | --- | --- | --- |
  | 8 | 1.1e-2 mm | 5.2e-5 mm |
  | 12 | 2.1e-3 mm | 5.1e-6 mm |
  | 16 | 6.8e-4 mm | 1.1e-6 mm |

- **Round it (v):** a polynomial quarter circle per face, of degree 8, matched to the circle's derivatives at the
  quarter points and through its midpoint (1.7e-8 of the wire's radius). The section cannot be the exact rational
  circle: the importer reduces any rational surface to a polynomial one (0.01 mm here), by design.
- **Each face is one surface over the whole coil:** 4 faces and 2 planar caps, 12 edges.
- **Span count:** the spans per turn are the fewest of 4, 6, 8, 12, 16, 24, 32, 48, 64 that keep the tube within the
  coil's tolerance and within 1.5e-7 of R + r. One span is measured; a screw carries it onto the others.
- **Traces:** each face carries its four trims as exact iso-line PCURVEs.

**The balance, measured.** brep-bench grades a written STEP's volume and area to 1e-6, measured by its own exact
measurer (harness/mass). On helical-pipe, relative volume error:

| section | 12 spans/turn | 16 | 24 | 32 |
| --- | --- | --- | --- | --- |
| degree 6 | −2.4e-6 | −2.4e-6 | −2.4e-6 | −2.4e-6 |
| degree 8 | +3.7e-7 | +5.3e-8 | −1.0e-8 | −1.5e-8 |

Degree 6 sits inside the circle on average and fails at any span count (a first version shipped it and the bench
graded both helices wrong). Degree 8 at 16 spans per turn gives:

- helical-pipe: volume +5.3e-8, area +4.3e-8;
- helical-pipe-forty-turns: volume +5.3e-8, area +4.3e-8.

That is about 19× inside the grade. The surface target 1.5e-7·(R + r) selects it.

Faces 98 → 6.

### PCURVEs on B-spline faces

The authored-export elision counted an iso-line trace on a B-spline face as derivable and dropped it. A reader
projects for such a trace, which was 57% of the helix's re-import. A trace on a B-spline face is now never counted
derivable:

- an all-analytic body still writes no PCURVEs;
- a body with spline traces writes all its traces, analytic ones included.

A per-trace rule (write only the spline traces) was tried and dropped. The importer grades a body with some traces
written and others recovered as Degraded, and the ctc01 hole-revision golden caught it.

With the traces written, PCURVE recovery on the helix's re-import fell from 24% to 2%. What remains is the
orientation step's tessellation (about 46%), the next item.

## Follow-up 2: what cadrs does that we do not, and the self-reimport

cadrs (556 of 581, median 2.8 ms, the three-turn helical pipe in 6.7 ms) writes its STEP and stops. Every Aetheris
compile route exports its body and imports the file back (`firmament.step-reimport`): the runtime body is what the
file says. Cold and native, that re-import is most of a curved case's time:

| Case (AOT runner, own clock) | With re-import | Without (measured with a temporary switch) |
| --- | --- | --- |
| sweep/helical-pipe | 167 ms | 28 ms |
| sweep/helical-pipe-forty-turns | 1,386 ms | 169 ms |

Across the 104 passing sources, our own STEP read back with the cache defeated (warm): 4.8 s in all, median 7.3 ms;
63% of it is orientation qualification (a display mesh measured only for its volume's sign) and 16% PCURVE recovery
(1,025 lift samples per analytic coedge, 8,193 per spline coedge).

### Landed

- **Helix tube error measure.** The ladder measured each rung with a 50-step golden-section search per sample and
  rebuilt a helix evaluator per evaluation. Newton on the screw angle, with the screw's closed-form derivatives:
  26–184 ms → about 3 ms, the same rungs, a byte-identical STEP.
- **Volume-only meshes.** `DisplayTessellationOptions.VolumeOnly` (set by the orientation resolver on every pass):
  a face whose trim is its whole parameter rectangle is sampled by its surface's turning, since no neighbour must
  meet it; and a single-loop torus face enclosing a whole period is meshed as one period, not the bounding box of
  its seams' staircase (four times its area, every triangle classified). A whole torus: 178 ms → 0.9 ms
  (31,752 → 980 triangles); `boolean/half-torus` orientation 99 → 2 ms.
- **Rectangle grids skip classification.** A grid laid over a trim that is its own rectangle no longer tests each
  triangle against the trim.

### Rational section: our importer, not the bench

The bench grades the STEP with `harness/mass`, which integrates rational surfaces exactly. A rational quarter-circle
section carried by the screw cubic is exactly the cubic's image of the true circle (the carry is affine in the point),
so the section error vanishes at degree 2: volume +6.8e-8, area +5.1e-8, STEP 3.2× smaller. It was not shipped: every
route re-imports, and our importer reduces rational surfaces to 0.01 mm, so the runtime body would drift from the file.

### Not done

- Orientation by exact volume: the divergence theorem over each face's PCURVE loops (as `harness/mass` and cad-kernel
  do) instead of a mesh. Removes the remaining orientation cost on partial tori, spheres and spline tubes.

### PCURVE lift certificates (landed after)

`BrepPcurveLiftBounds.TryAnalyticBound`: where the lift `S(P(t)) − C(t)` has a closed form it is bounded, not sampled.
A line on a plane, or a cylinder's or cone's straight generator, lifts affinely (largest at an end); a circle traced
by an ellipse on a plane, or along a parallel or meridian of a cylinder, cone, sphere or torus at the angle's own rate,
lifts as `A + B cos t + D sin t` (no more than `|A| + √(|B|² + |D|²)`). Coefficients come from three points and two
more must agree, or the sampled qualification runs as before. Across the 104 passes: PCURVE recovery 781 → 163 ms,
median re-import 7.1 → 3.5 ms (`boolean/drilled-plate` 174 → 21 ms).
