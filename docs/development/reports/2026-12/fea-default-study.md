# Benchmarks, any solid, and a default study

`aetheris fea` used to solve once, on linear cells, on the grid the author typed, and accepted boxes and plates. It now runs a refinement study on quadratic cells, from a grid it picks, on any one-body solid, and states an estimated error beside the peak. This covers the last three steps of the accuracy plan.

## Benchmarks

`TextbookBenchmarkTests` solves shapes with known answers the way the CLI does, each peak from two starting grids. The error must be inside a fixed tolerance and inside the study's own estimate.

| Case | Truth, von Mises | CLI | Unknowns |
| --- | --- | --- | --- |
| Plate with a hole | 30.98 MPa | 30.95 | 23,178 |
| Thick tube, Lame | 116.67 | 116.82 | 8,955 |
| Half-ring curved bar, Golovin | 64.41 | 64.65 | 9,906 |
| Twisted shaft, Coulomb | 110.27 | 110.36 | 17,223 |

A bent round rod and a bent square bar are checked by stress at half length and by end travel.

The plate's truth was wrong before. The earlier 31.4 MPa came from a model with a symmetry plane where the fixture has a roller on one edge. The same fitted twenty-seven-node cells with the fixture's own supports give 30.98.

## What the benchmarks found

- **Slivers.** From 25 x 13 x 1 cells the plate study converged on a peak 7% high: two cycles agreed, both wrong. Nodes that only touch a sliver took its stress. A quadratic is now fitted around cut cells to the stress inside the material. Over 37 grids on four shapes the final code is at most 2.5% off, on the plate, and at most 0.4% on the other three.
- **Refinement of single cells.** Splitting only the cell at the peak left it beside a jump in cell size, and some studies ran to the maximum level. The peak's neighbourhood is now split together. An error above 4% splits twice at once.
- **False agreement.** Convergence also needs the stress error in the peak's own cells to be under 3%.
- **Aggregation.** A sharp-cornered angle lost 2% of its strain energy in the last cycle: far nodes of quarter-full cells were tied to small neighbours. Quadratic cells now give up nodes at 0.1% of full support, not 2%, and only to an adjacent root.
- **Displacement.** The largest displacement was read at grid nodes, which can lie outside the part. It was 1.4 times too large on the twisted shaft. It is now read in the material.
- **Clamps.** The stress at the edge of a rigid clamp has no finite value. The study used to chase it. It now leaves one starting cell out around such faces and names the stress there.
- **Yield.** A singular corner over yield no longer fails a study. It gives a warning that the value says nothing about yielding.

## Any solid

A body without a region of its own is built, exported, read back and analysed as its BRep. Three things made that work:

- **Inside and outside.** The kernel's three-ray test cannot place points in a part with quarter cylinders. `BrepOccupancy` decides by which side of each nearby surface a point is on. `SolidWinding`, the winding number of a fine mesh, settles each combination of sides once per block of space, and is trusted only as far as the mesh's measured error.
- **Curved walls.** `Pressure`, `Force` and full `Fixed` take cylinders, cones, spheres and tori, integrated on the exact surface.
- **`Moment`.** A new load: a pure couple on one face, with traction growing linearly from its centre. Torsion needs it.

Occupancy was compared with Open CASCADE at 6,000 random points on each of 21 parts, among them NIST's CTC and FTC models. Fifteen agreed at every point. CTC-02, CTC-04, FTC-07, FTC-11 and an SO-101 arm differed at one or two points. FTC-10 differed at 32; three of those were followed by rays and a boolean, and Open CASCADE's classifier was the one in error. The point on CTC-04 is ours: a pocket 0.4 mm from a surface that the block's samples miss. The rest were not examined. `nist_ftc_08_asme1_ap242-e1-tg`, which carries tessellated faces, differed at 2% in an earlier version of the query and is left out here.

Two kernel faults were fixed on the way. `face(-Y)` and its like did not resolve on parts with arcs, because an arc counted as its whole circle. The trim of a planar face with arcs could come out self-crossing.

## Speed

The factor's ordering now picks the plane with the fewest coupled blocks and not the middle of the longest side. On refined grids it halves the factorization. Cut-cell stiffness is reused between cycles. From a cold command line the cases here take 3 to 14 s. ShapeKit's command takes 1.9 s on the plate and reports 32.0 MPa, about 3% high.

In the browser every .NET call was running over ten times slower than it should. The runtime kept its symbols, so Chromium started it with debugging on. The SDK now turns that off: the cantilever study went from 305 s to 17 s and the layered plate from 69 s to 12 s. The browser study is held to 9,000 unknowns and four grids. The plate with a hole takes about 50 s in the interpreted runtime and reads 31.00 MPa, unresolved, with a 2.5% estimate.

## Limits

- The study is slower than ShapeKit's single solve by a factor of about five.
- The error is an estimate. It was large enough on all 37 grids, but that is four shapes.
- A `Compose` with a 180 degree arc ending on the x axis fails to build ("internal arrangement failure"). `Extrude` of the same profile works. Not fixed here.
- Stock drilled from its side reports no feature names, so its bores cannot be named in a condition.
- Helios's contour view still draws only boxes and plates with through openings, so the browser refuses other solids.
- One body only. The two-body contact spike still uses linear cells.
