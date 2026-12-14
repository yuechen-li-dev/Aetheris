# Eccentric cross-drilling and numerical cylinder–torus intersections

The [cross-drill materializer](cir-cross-drill-region.md) now handles a signed offset between perpendicular axes. A second experiment found and fitted two or four cylinder–torus loops without a pair-specific intersection evaluator. Discovery kept working when the fitted curves stopped working.

## Eccentric through holes

The kernel already had an offset evaluator for fillets. The cross-drill path now uses it, including the offset in the axial and host-angle fourth derivative bounds used to fit the edge and its pcurves. With host radius R, tool radius r and offset e, the axial coordinate involves `sqrt(R² − (e + r cos t)²)`. The longest cut has half-length `sqrt(R² − max(0, |e| − r)²)`. A finite tool must cover that chord and clear the host ends. Tangency, side breakout, clipping and oblique axes stay outside this strategy.

For a Ø10 × 20 mm host, the regressions include offsets ±2.5 mm with a Ø2.5 tool, and ±3.99999 mm with a Ø2 tool. The latter leaves 0.00001 mm of side clearance. At 3.5 mm offset a centered 9 mm long Ø2 tool works and 8.5 mm is too short.

Tests check the signed bore location separately because mirroring preserves volume. They also check the pcurves, closed outward mesh, deterministic STEP round trip and volume against independent chord integration. Among the eccentric cases, the worst measured lift error was below 1.41 × 10⁻⁷ mm and reimported volume error below 5.1 × 10⁻⁷ mm³. Aetheris CLI classified four exported samples as enclosed manifolds. FreeCAD 1.0 read each as one valid closed four-face solid.

## Numerical traces

`CirNumericalRingTrace` takes [restricted-field discovery](cir-ssi-discovery.md) on the cylinder wall. It groups adjacent axial cells into bands. Opposite interval signs and a lower bound on crossing slope establish a single root per generator in each band. The bands must match in axial order all the way around the wall. The solver bisects the CIR field, differentiates along the two surfaces and fits cubic splines in 3D and in both unwrapped UV charts. Incomplete searches, cap contact, ambiguous roots and exhausted budgets return no partial branches.

The torus has radii 6 and 2 mm and axis Z. The 24 mm cylinder is rotated about Y, then translated. Counts below are for depth 8 in the original frame. Errors include a second run with both surfaces moved rigidly.

| Cylinder radius, tilt and center (mm, rad) | Loops | Interval queries | Candidate cells | Spans per loop | Max 3D error (mm) | Max UV lift error (mm) |
|---|---:|---:|---:|---:|---:|---:|
| 1.2, 0.19, (6, 0.1, 0) | 2 | 2,261 | 604 | 256 | 8.74e−9 | 6.36e−9 |
| 0.82, π/2 − 0.07, (0, 0.43, 0.1) | 4 | 4,325 | 1,101 | 128 | 5.80e−8 | 3.39e−8 |

At 4,096 off-grid angles per branch the test independently bisects `(x² + y² + z² + 32)² − 144(x² + y²)` in fixed reference windows. This caught a 1.24 × 10⁻⁷ mm miss that passed both surface checks. The fit now checks drift to the same generator plus field residual divided by the minimum crossing slope. These are sampled errors. Readiness reports diagnostic traces only and never promotes them to exact trims or STEP.

## Where the fit stops

Keeping the second setup, vary the cylinder elevation above the torus plane by 1° at a time. FreeCAD 1.0 `Part.section` closed-wire counts agreed at all 31 angles with the existing marching squares and contour stitcher after identifying the two copies of the cylinder seam for counting in the test.

| Elevation | Closed loops | Numerical fit |
|---|---:|---|
| 0–10° | 4 | Four fitted branches |
| 11–12° | 3 | Deferred |
| 13–27° | 2 | Deferred |
| 28–29° | 1 | Deferred |
| 30° | 0 | Interval exclusion |

The contour vertices had field residuals up to 0.000546 mm. Use these chains as seeds. At 11° a loop turns back in cylinder angle, so a single axial function per branch no longer works. The next experiment should follow the stitched chains with local pseudo-arclength continuation, preserve continuous UVs across seams and repeat the 10°/11° comparison. Loop counts alone cannot qualify an edge for a solid.

## Reproduction

Run the Release tests in `Aetheris.Kernel.Firmament.Tests` filtered to `CirCrossDrillTests`, `RestrictedCylinderTraceTests` and `CirNumericalRingTraceTests`. The tests include the independent quartic check and recorded FreeCAD loop counts. FreeCAD is only needed to regenerate the external control.

The affected Release lane including slow tests passed 7,516 tests across 21 projects with zero skips. After adding the periodic sweep regression, the three focused classes passed all 42 tests.
