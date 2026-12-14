# CIR cross-drill region and STEP round-trip (M5)

A rigid cylinder minus a smaller, perpendicular through cylinder now has a bounded strategy in `CirBrepMaterializer`. This is a local edit to a newly prepared cylindrical stock body. The input must be a CIR subtraction with crossing axes. A clearance band must separate the two openings and keep both cutter ends outside the stock, with both openings clear of the end caps. A swapped cutter, partial cut or unresolved trace returns no body.

## Ownership and edit boundary

The registry uses the existing judgment engine and replay matching. M3 searches both source walls. M4 traces both openings and checks them against the candidate cells. Its certified fits travel with the surface intersection branches into the same splice used by `BrepDiametralCrossHole.Build`. The splice retains the actual 3D curves and translates the U controls of each pcurve to place the seams. The knots, V coordinates and physical curves stay unchanged.

The stock seam lies between the openings. Each opening is split into two edges at 0 and π, with opposite coedge uses on the host and bore. The cut adds two inner loops to the host wall and one inward-facing wall between them. The caps, stock edges, outer loop and trims stay intact. The kernel checks topology, opposite uses, bindings, pcurves and export preflight before returning a body. Tests compare the source STEP text before and after the edit, check retained entity identity and verify that both halves reference the original fit.

## What broke during verification

- The R1.25 tilted case had 400 open mesh edges. The exponential annulus chart failed on a long bore and the fallback sampled its trim differently from the adjacent face. A second chart attempt compresses the straight cylinder generators and limits the chart radius ratio to ten, retaining the boundary samples. The initial compression alone still failed at R0.1 and R0.25.
- At R4.99999 the host and bore triangulations used the same chords between nearby openings, leaving four triangle uses per chord. Splitting those interior bridges on the host after Delaunay flips keeps them on the correct surface. Boundary edges remain untouched.

An additional local sweep of the shared kernel builder reimported 14 STEP files and checked closed display meshes at radii 0.1, 0.25, 0.5, 1, 1.5, 2, 2.5, 3.5, 4, 4.5, 4.9, 4.99, 4.999 and 4.9999 mm on 5 mm radius stock. All 14 passed after the chart bound.

## Checks

Run `dotnet test Aetheris.Kernel.Firmament.Tests -c Release --filter FullyQualifiedName~CirCrossDrillTests --logger "console;verbosity=detailed"`. The test integrates the exact rectangular overlap of the two chords at each transverse coordinate, using a sine substitution and 4,096 midpoint samples. It compares this independent estimate to boundary volume before and after AP242 interchange. Volume tolerance is 0.0001 mm³, pcurve lift tolerance is 0.000001 mm. Both native and reimported display meshes must be connected, closed and outward.

| Bore radius (mm) | Reference volume (mm³) | Reimport volume (mm³) | Maximum sampled lift error (mm) |
| ---: | ---: | ---: | ---: |
| 0.1 | 1570.482183 | 1570.482184 | 4.54e-7 |
| 1.25, rotated and shifted axially | 1522.095493 | 1522.095497 | 3.74e-7 |
| 3 | 1301.425999 | 1301.426001 | 1.93e-7 |
| 4.99999 | 904.131660 | 904.131661 | 7.56e-8 |

The Aetheris CLI classified the R1.25, R3 and R4.99999 STEP files as enclosed manifolds with four faces, eight edges and six vertices. FreeCAD 1.0 read each as one valid, closed solid. Its default volume for R4.99999 was 904.154980 mm³. Sampling its four imported spline edges at 16,384 intervals each found maximum position error below 6.7e-9 mm. Integrating the cross sections from those edge samples gave 904.131665 mm³. FreeCAD's point classifier also distinguished the solid ligament from the adjacent void. The default volume discrepancy remains unexplained. Reproduce the independent check on centered stock along X with a Z through-hole by traversing each of the four half-edges at uniform parameter increments. Sum trapezoids of |xz| against |dy| and subtract that removed volume from 500π. At 4,096 intervals per edge this gives 904.131726 mm³, converging toward the value above. The local STEP files, inspection viewer and probes live under ignored `artifacts/local/cir-region/`.

All 12 focused tests passed. The Windows Release `affected --include-slow --jobs 2` lane with `DOTNET_PROCESSOR_COUNT=2` passed 7,495 tests across 21 projects with two optional PDF rasterization tests skipped. Rerunning the Drawing project with `AETHERIS_TEST_PDFTOPPM` configured passed all 16 including those two.

## Scope

The CIR strategy consumes placed operands directly. The legacy primitive plan lowerer still handles translations only. There is no new authoring syntax or UI. Generic topology dry runs remain diagnostic. This witness does not establish a general SSI solver, arbitrary imported-stock editing, blind cuts, eccentric cuts or equal-radius contact.
