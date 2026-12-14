# Cross-drill intersection curves and pcurves (M4)

The bounded surface intersector returns the two regular loops for perpendicular cylinders with crossing axes and unequal radii. Each branch has a 3D cubic B-spline and two cubic UV splines, all parameterized by the smaller cylinder's angle from 0 to 2π. Both pcurves follow the 3D curve's direction. U is continuous across each cylinder seam and interpreted modulo 2π. V is measured in millimetres from the original support's origin. The 3D loops close. The smaller cylinder's UV trace advances by one turn.

## How to use it

Pass the two `SurfaceGeometry.FromCylinder` supports to `BoundedSurfaceIntersector.Intersect` with full angular domains and the actual V limits. Inspect `Branches` even when `SelectedBranch` is null. An optional seed on A picks the branch on the same side of the smaller cylinder's axial midplane at the crossing. A seed in that plane leaves the choice open. Returned pcurves always correspond to the original A/B order.

The surface API reuses the exact `CylinderCylinderIntersectionCurve` from the kernel's diametral-hole construction. Its value and derivative drive adaptive cubic Hermite traces on all three curves. On each span the error bound now retains the local sine factors of the odd derivatives. The former whole-period worst case exhausted the 16,384-span budget for R5 against R4.99999. The refined bound uses 1,012 3D spans and 608 and 596 UV spans on the same case. Cubic UV spans share endpoints, with interior knot multiplicity three. Every knot and midpoint of the combined subdivision is checked by lifting both UV splines to the supports.

In Firmament, `RestrictedCylinderTrace.Trace` takes the two [M3 searches](cir-ssi-discovery.md). It checks samples of each exact branch against retained cells in both original charts. The readiness report exposes the branch count and lift errors. Incomplete searches and uncovered samples produce no qualified result. The analytic evaluator supplies branch topology here. The CIR check does not demonstrate a general numerical tracer, prove completeness or alter emission readiness.

## Evidence

Run `dotnet test Aetheris.Kernel.Firmament.Tests -c Release --filter FullyQualifiedName~RestrictedCylinderTraceTests --logger "console;verbosity=detailed"`. The tests evaluate 4,097 points per branch against independent radial equations and lift both pcurves using the original CIR charts. Maximum sampled errors in mm across both branches follow.

| Radii (mm) | 3D spans per branch | 3D error | Edge to lifted pcurve |
| --- | ---: | ---: | ---: |
| 5 and 3 | 256 | 1.25e-8 | 1.93e-7 |
| 5 and 4.99999 | 1,012 | 6.69e-9 | 7.56e-8 |
| 5 and 5.00001 | 1,012 | 6.69e-9 | 7.56e-8 |

Values rounded up. Default edge and lift tolerances are 1e-7 and 1e-6 mm. Additional local runs with twenty rigid placements per pair passed all 60 regular cases and explicitly deferred all 20 equal-radius cases. Local inspection files under ignored `artifacts/local/cir-ssi-trace/` include `trace.html` and `cylinder-traces.json` with the spline controls, knots and synchronized samples for the three regular pairs.

All ten focused tests passed. The Release CLI validated the Helios basic bracket. The first two runs of `affected --include-slow` across 21 projects had three and one display tessellation timeouts respectively. The second run passed 7,482 tests and skipped two. Its remaining failure was the planetary GLB ring, which exceeded the wall-clock budget on a planar face. All eight GLB export tests passed in isolation. A separate Assembly run failed a different planetary incremental compilation test. Repeating the Assembly suite with `DOTNET_PROCESSOR_COUNT=2` and unchanged budgets passed all 491 tests. The concurrent lane remains timing-sensitive.

## Boundary

Radii within the requested intersection tolerance, oblique or offset axes, partial angular trims and axial clipping are deferred. A whole branch outside the axial domain is excluded. A partially clipped branch defers the entire result. A curve on an infinite cylinder is insufficient evidence that a finite wall contains it. This pass creates no face splits, solid, STEP topology or new editing command.
