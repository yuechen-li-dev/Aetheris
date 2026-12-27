# FEA: cut-cell consistency and adaptive refinement

## Rotated-body patch test

A ν = 0 bar in tension, clamped and rotated 23° about Z and 11° about Y, must carry exactly uniform stress. It did not: nodal error inside the body was 7.7% of tip travel on a 10×4×2 lattice and 3.7% on 20×8×4, with cell stress spread over 0.78–1.09 of nominal. Two independent defects:

- **Staircase volume integration.** Cut cells were integrated by occupied sub-cell midpoints. Putting the exact linear field into the assembled system showed the residual on free nodes, from the volume term alone: the staircase gives the free surfaces spurious tractions. Error tracked the sub-cell order (q6 7.7%, q12 1.6%, q24 0.13%, q48 0.06%; production used q4).
  Fix: a 27-point rule on the cell's Gauss–Legendre nodes, weighted to the occupied region's triquadratic moments. All stiffness integrands (trilinear and incompatible-mode gradient products) are triquadratic, so cell stiffness is exact up to the moments. Moments come from bisection with three-valued lattice labels; a box whose crossings are coplanar and whose labels all agree with the plane is clipped exactly (collapsed Gauss on the clipped polygons, 2-point Gauss along the column), others bisect to depth 4. An oblique half-space cut integrates its volume to round-off.
- **Nitsche disqualified by any sliver.** Nitsche was admissible only if the minimum fraction over *all* active cells was ≥ 1e-4, so one sliver anywhere switched the clamp to strong nearest-node constraints, pinning nodes up to half a cell off a rotated face. The old midpoint rule hid it by quantizing fractions to 1/64; the fitted rule exposed it (fine compound case blew up to 570% error). Fix: the check covers only the cells carrying the trace.

Also: an aggregation root must give every corner adequate support and have no hanging corner (a 53%-full cell kept a corner with 0.6% support as an unknown); sliver cells with fitted volume but no sample points stay active instead of silently dropping material; cut-cell quadrature runs in parallel into fixed slots.

| Rotation, lattice | Before | After |
|---|---|---|
| Z 23°, 10×4×2 | 0.74% | 0.05% |
| Z 23° Y 11°, 10×4×2 | 7.7% | 0.24% |
| Z 23° Y 11°, 20×8×4 | 3.7% | 0.08% |
| Z 7° Y 3°, 20×8×4 | — | 0.22% |

Cost: STEP cantilever quadrature 0.56 s → 4.6 s (2 cores). Imported B-rep point classification is ~45 µs and the fitted rule needs ~1,700 per cut cell; analytic bodies got cheaper (pin-plate 0.49 → 0.15 s). `CompoundTinySupport` now asserts Nitsche and a diagonal ratio ≤ 10⁴: the clamp's penalty (γ = 100) lifts the clamped diagonals by that factor; median-to-minimum diagonal is 21.8 and Jacobi PCG converges in 587 iterations.

## Octree lattice

`LeafMesh`: leaves keyed by their minimum corner on the finest lattice, split from `RefinementBox`es, 2:1 balanced across faces, edges and corners between occupied leaves. A node on a larger occupied leaf's face or edge hangs: it follows that leaf's trilinear weights, resolved through the existing raw→effective node maps. Root search is bucketed by analysis cell with distance in the root's own size; Nitsche uses the carrying leaf's edge. The unrefined path is bit-identical to before (every JSON field except timings, five fixtures). A refined bar with 60–276 hanging nodes is exact to 4e-13.

## Adaptive study (`--adapt`)

Per leaf: Zienkiewicz–Zhu indicator (complementary energy of recovered minus element stress) and peak recovered stress over the peak search's candidate points. JudgmentEngine argmax per leaf: `RefinePeak` (leaf touches the peak, score 1) > `Refine` (0.6·indicator share + 0.4·stress share², −0.05/level) vs `Keep` (0.5); refine inadmissible at the maximum level or past the DOF budget; leaves offered in descending value. Converged only when peak and energy change < 2% / 0.5% in a cycle that followed refining the peak's own leaves. Classification, cut-leaf quadrature and surface points are cached across cycles by a level-independent leaf key.

| Fixture | Uniform | Adaptive |
|---|---|---|
| Hole plate (ref. 31.4 MPa plane stress) | 29.15 MPa, 109k DOF | 30.43 MPa, 9.5k DOF, converged |
| Pin plate | 4.26 MPa, 63k DOF, rising | 4.40 MPa, 6.1k DOF, converged |
| Slotted strap | 2.675 MPa, 114k DOF, rising | 2.668 MPa, 9.0k DOF, converged |
| Clamped cantilever | — | 19.7 → 37.0 MPa into the clamped edge, unresolved, singularity named |
| STEP cantilever | — | 64 → 155 MPa into a support corner, unresolved; 135 s |

The first verdict rule (peak and energy changes alone) declared both the hole plate and pin plate converged while the peak sat on leaves the cycle had not refined (29.66 and 4.26 MPa). The peak-first candidate and the tested-peak rule fixed both.

Tests: `SolidElementAccuracyTests` (rotated patch test with Nitsche asserted, oblique fitted volume), `AdaptiveRefinementTests` (refined patch test, 2:1 balance, hole-plate study within 5% under 20k DOF, clamped edge unresolved), `FeaCliTests` (`--adapt` report, option conflicts). FEA 105/105.

## Open

- The recovered peak near a tangential cut (slot arc leaving a lattice plane) depends on sample density: 4 samples per axis rose to 2.87 MPa where 6 settle at 2.67.
- Imported B-rep classification dominates STEP studies; a faster kernel point query is the lever.
- The fitted rule is first order where non-planar features (edges, corners) cross a cell; this is the remaining 0.1–0.2% in the rotated patch test.
