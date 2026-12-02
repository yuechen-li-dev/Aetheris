# Volume, area and centroid from the exact boundary

Date: 2026-12-01

## What changed

`BrepBoundaryVolume` measures a closed body by the divergence theorem over its exact surfaces and trims:
`V = ⅓ ∮ x·n dA`, `A = ∮ |n| dA`, `∫ x dV = ¼ ∮ x (x·n) dA`. On a face `n dA = (S_u × S_v) du dv`, and Green's
theorem turns the integral over the trimmed region into a line integral round the face's loops through their
pcurves (`−∮ H du`, `H = ∫ f dv`). No mesh, no inside/outside query.

- Derivatives: closed forms for planes, cylinders, cones, spheres, ellipsoids and tori; basis-function
  derivatives for B-splines (rational by the quotient rule); a fourth-order difference for linear extrusions.
- Quadrature: Gauss rules exact on a polynomial spline's knot spans (traces along a spline face are cut at its
  knots), eighths of a turn on angles, exact low-order rules on rulings, three points per polyline segment,
  adaptive Gauss–Kronrod elsewhere.
- Regions: periodic parameters are unwrapped along each loop; a loop through a pole jumps along the pole's
  line; a winding loop is closed by the pole on the region's side or by another winding loop. On an open
  surface the loops bound one region whichever way they run. On a sphere or torus the region is the side the
  loops keep on their left about the face's normal (STEP's convention; the evidence is the 98 exact volumes
  below), so a body whose open faces show its loops do not follow it is refused there.

Uses:

- `BrepMassProperties.TryEvaluateExactVolume` falls back to it after the closed-form recognizers
  (`ExactBoundaryIntegral`); `Assert Volume` and `aetheris measure` use it, with an interval from its stated
  bound (quadrature estimate plus each pcurve's lift deviation along its edge at the part's reach).
- The STEP importer's orientation resolver takes each component's volume sign from it, under the candidate
  orientation, before meshing; traces the file omits are recovered on a copy first. The mesh remains the
  fallback when a face has no evaluator or a volume is not clear of its error.

## Evidence

Against the bench's exact reference values, our own exported STEP read back, 104 passing sources:

| | Result |
| --- | --- |
| Evaluated | 98 (6 have an edge whose pcurve the importer does not recover: ellipse edges on ellipsoids and elliptic cylinders, one spline prism) |
| Volume within 1e-6 | 98 of 98; median deviation 4e-16; 90 within 1e-9 |
| Largest volume deviations | 2.1e-7 Steinmetz common, 5.3e-8 helical pipes: the bodies' own approximations (traced intersections, the tube's cubic carry), not the integral's |
| Area within 1e-6 | 97 of 98; median 3e-16; twisted-duct 2.1e-6 (polyline trims of curved edges on its planar faces) |
| Time, warm | median 0.7 ms a body; 40-turn helical pipe 0.57 s |

Re-reading our own STEP (cache defeated), orientation qualification: 2,490 → 1,141 ms over the 104 sources;
whole tori and circle sweeps from 100–430 ms to about 1 ms, the 40-turn pipe 1,200 → 370 ms. The median
re-import is about 0.7 ms slower: pcurves are now recovered twice (in the resolver and after it).

Tests: `BrepBoundaryVolumeTests` (box, cylinder, sphere, torus volume, area and centroid against closed forms;
the exact-route selection; a face turned on an open surface). Three tests that pinned "no exact volume" now
measure it: a fillet body (checked against the mesh estimate to 0.5%), the tight sphere assertion (exact before
SDF, as documented), and a path-feature body (the boundary integral, not the fillet recognizer).

## SDF

The final-body SDF route (October) qualifies volume for bodies a recognizer understands completely and gives
an interval from occupancy; on a general imported part its point queries return Unknown for half the samples.
Occupancy converges with cell size; the boundary integral converges with quadrature order and needs no
inside/outside decision. The SDF route stays for explicit `--sdf` measurement.

## Follow-up: pcurves once, splines along their iso-curves

- The importer now validates and recovers pcurves before resolving orientation (they depend on topology,
  geometry and bindings, not on which way faces run), so the resolver reads the recovered traces and nothing is
  built twice. Re-reading our own STEP for the 104 sources: median 4.3 → 2.6 ms, orientation 1,141 → 714 ms.
- A spline's inner integral holds one parameter fixed, so its basis there is the same at every point: the net is
  collapsed once to that iso-curve and the derivative across it, and each point is a curve evaluation on flat
  arrays (knots found by binary search, not filtered per call). 40-turn helical pipe 1,065 → 135 ms, 3-turn
  32 → 11 ms; volumes unchanged (98 of 98 within 1e-6), largest area deviation 2.1e-6 → 2.1e-7.

## Not done

- See [CTC boundary recovery](ctc-boundary-recovery.md) for subsequent fixes to ellipsoid trims, collapsed spline
  boundaries, and the traced surface of revolution evaluator. The remaining corpus cases need a separate audit.

Verdict: success. Exact volume, area and centroid for any closed body with traced faces of the supported kinds,
and the importer's orientation sign without a mesh.
