# Constructing a solid from cylinder–torus traces

The [continuation sweep](cir-pseudo-arclength.md) now produces actual trimmed solids for all 31 inclinations. The [FreeCAD tool](../../../../tools/Aetheris.FreeCad/README.md) reproduces the experiment with `cut-sweep`. FreeCAD 1.0.2 and OCCT 7.8.1 ran as external checks. They supply no topology or geometry to the Aetheris constructor.

## Construction

`CirRingSubtraction.Build` takes a CIR subtraction, discovers the wall contours and follows the oriented branches. The cutter must extend beyond both ends of the projected stock. The torus gets a rectangular chart with two paired circular seams. Gaps in the angular control hulls place the cuts clear of the openings. Each opening shares two bounded spline edges with the reversed cylindrical face. Each coedge carries a pcurve on its own support.

A curve with zero winding bounds a cylindrical disk. Oppositely winding curves pair in height order to bound a band with a shared generator seam. This changes the number of handles without any angle-specific construction rules.

| Tilt above the torus plane | Openings | Cutter faces | Genus |
|---|---:|---|---:|
| 0–10° | 4 | Two bands | 3 |
| 11–12° | 3 | One band and one disk | 2 |
| 13–27° | 2 | Two disks | 1 |
| 28–29° | 1 | One disk | 1 |
| 30° | 0 | None | 1 |

The initial meshes failed even on untouched stock. Removing both paired seams lost the outer rectangle, and endpoint proximity could not distinguish the opposite traversals of a closed circle. The display mesher now preserves both cuts for this topology, unwraps each opening as a whole and triangulates the one-period chart using the existing edge-bound mesher. The two sides of a seam share the same 3D samples.

## Measured results

Every STEP loaded as one valid closed solid in FreeCAD. The Euler characteristic from the native cut agreed with the imported STEP and both Aetheris meshes at every angle. Both original and reimported BReps passed topology checks, paired edge usage, all-coedge lift checks and export preflight. All 62 binary STLs were closed and consistently oriented in FreeCAD. Aetheris also checked connectivity, outward orientation and agreement between the BRep and mesh Euler characteristics.

| Maximum absolute discrepancy | Result |
|---|---:|
| Sampled pcurve lift | 6.11e−8 mm |
| Aetheris volume after STEP reimport | 1.01e−8 mm³ |
| Volume against independently integrated FreeCAD cut | 4.10e−7 mm³ |
| Volume against independently integrated FreeCAD STEP import | 3.53e−8 mm³ |
| Signed mesh volume on identical STL triangles read in both tools | 1.71e−13 mm³ |
| Mesh volume versus solid | 0.772% |

At 29° Aetheris removed 0.000289247879 mm³. FreeCAD's common solid measured 0.000289248453 mm³. The viewport mesh is unsuitable for inferring a cut this small from a change in total volume.

FreeCAD's default whole-solid volumes differed by up to 0.010994 mm³ on the native cut at 7° and 0.005167 mm³ on the STEP import at 12°. Its default STL volumes differed by up to 0.002282 mm³. The JSONL retains these estimates. The tighter checks integrate the actual FreeCAD edge geometry using two nested trapezoid rules with Richardson extrapolation and sum the loaded STL triangles in double precision. The common-solid comparison checks the removed material separately.

## Limits

This is an opt-in construction experiment. It does not enable arbitrary CIR Booleans or expose a new Helios command. Caps cutting the stock, ambiguous contacts, a torus needing multiple trim charts, and nonmonotone winding rims are outside the admitted family. A successful sampled trace still lacks a general proof of coverage between samples or at singular inclinations.

## Reproduction

Run `dotnet run -c Release --project tools/Aetheris.FreeCad -- cut-sweep` at the repository root with FreeCAD configured. The JSONL records topology, volumes and mesh checks per inclination. Run `python scripts/test-lane.py affected --include-slow --jobs 2` for the ordinary Release regression lane. It passed 7,524 tests across 21 projects with no skips. The six new tests cover the transitions, shallow contact, interval exclusion and rejected inputs.
