# Following cylinder–torus curves through turns

The [previous tilt sweep](cir-eccentric-and-numerical-ssi.md) found all the loops but lost the fit at 11°. The same cylinder now traces through both turns of the merged 13.158 mm loop. All 31 inclinations agree with FreeCAD, including the empty result at 30°.

## Method

The ordinary route keeps axial bisection for complete, monotone bands. When that description fails, the continuation route joins the two copies of the cylinder seam for contour connectivity. It takes one seed per closed chain. Tangent predictions and Newton corrections run in the unrolled wall chart (radius × angle, axial height), so both coordinates measure length. The correction holds displacement along the previous tangent fixed. Local slope, step size, tangent change, closure and contour coverage guard each trace.

The tracer builds a 3D cubic spline and two continuous UV splines with a common approximate arc-length parameter. It checks quarter spans for lift error and slope-adjusted field residual. It defers on unresolved contacts, open or ambiguous chains, cap contact and exhausted budgets. The output is sampled diagnostic evidence. It cannot authorize BRep edits or exact export.

## Results

| Elevation | Closed loops per case | Cases | Total loops |
|---|---:|---:|---:|
| 0–10° | 4 | 11 | 44 |
| 11–12° | 3 | 2 | 6 |
| 13–27° | 2 | 15 | 30 |
| 28–29° | 1 | 2 | 2 |
| 30° | 0 | 1 | 0 |

The depth-8 regression forces continuation even for branches that admit the shortcut. At 2,048 off-grid stations on each of 82 loops, it verifies both UV lifts and brackets a sign change in the independent torus quartic within the remaining 1e−7 mm budget. The largest lift error was 6.63e−8 mm (rounded). The default depth-10 route also returned the same loop counts. The test includes rigid placement, a partial turn previously refused, true tangencies and budget exhaustion.

The [FreeCAD connector](../../../../tools/Aetheris.FreeCad/README.md) rebuilt each fitted spline in FreeCAD 1.0.2 with OCCT 7.8.1. Both direct sections and shared edges of the common solids gave 82 closed wires, matched one-to-one. With 65 samples per edge the largest gaps were as follows.

| Reference | CIR to OCCT (mm) | OCCT to CIR (mm) |
|---|---:|---:|
| Direct section | 0.001024 | 0.001166 |
| Common solid | 0.000122 | 0.000141 |

Direct sections consisted of degree-one spans. Their discrepancies exceeded 0.001 mm at 10° and 27°. At 10° the direct section itself strayed 0.000423 mm from the supports, compared with 0.0000194 mm for the common-solid edges. The comparison preserves both results. Maximum absolute loop length difference against common edges was 0.0000201 mm. FreeCAD validates the topology and provides an external geometric comparison. The independent quartic checks test the tighter sampled accuracy target.

## Qualification

The Release `affected --include-slow` lane passed 7,518 tests across 21 projects with no skips. The solution rebuilt with the tool included. The separate FreeCAD smoke test passed. Both the connector and the Aetheris CLI agreed on the solid, face, edge and vertex counts for all four eccentric cross-drill STEP specimens.

Run `dotnet run -c Release --project tools/Aetheris.FreeCad -- sweep` to repeat the external comparison. The ordinary .NET regressions run without FreeCAD.

The subsequent [solid subtraction experiment](cir-ring-subtraction.md) constructs and tests an opt-in BRep from these traces.
