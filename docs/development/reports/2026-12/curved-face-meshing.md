# Curved-face meshing faults

## Fillets drawn as the rest of the tube

Two full circles bound two bands of a torus: the fillet, and everything else. `EdgeBoundTessellator` tells them apart by the direction the loops run in. A closed circle starts and ends at one vertex, so endpoints do not show its direction, and the correction for that was applied only to faces with paired seams. When both circles ran backwards the wrong band was drawn: a ring of 270 degrees in place of a 90 degree fillet.

| | Before | After |
| --- | --- | --- |
| STC-06, viewport mesh volume against exact | -1.68% | -0.03% |
| CTC-05, viewport mesh volume | 12,364,423 | 12,682,990 mm3 |
| FTC-11, viewport mesher at a 0.001 mm chord | 5,353 | 5,129 mm3 |

FTC-11 at the same chord with the non-presentation mesher gives 5,135 mm3. CTC-05 and STC-06 now export as STL; their shells were refused before because the ring faced the wrong way at both edges.

## Charts that never met their tolerance

A trim chart refines by splitting interior edges. It may not split its rim, whose samples the neighbour shares. An edge that starts on the rim can then get no shorter than half the rim's spacing, so a rim sampled more coarsely than the face's angular tolerance stalled the chart: "did not meet chordal and angular tolerances after 8 refinement levels".

A stalled chart now names the rim vertices it stalled at. The build halves the sample spacing of those edges, for every face on them, and tries again, up to four times.

| Chord, angle | Coil and leaning rod | CTC-05 turned stack |
| --- | --- | --- |
| 0.05 mm, 5 degrees | not run | meshes |
| 0.02 mm, 5 degrees | meshed before | stalled before, meshes |
| 0.02 mm, 3 degrees | stalled before, meshes | meshes |
| 0.01 mm, 3 degrees | stalled before, meshes | meshes |
| 0.005 mm, 3 degrees | stalled before, meshes | not run |

All results are watertight. A retry costs a whole build: the coil at 0.02 mm and 3 degrees takes 11 s.

## Folds at small sphere corners

STC-07 and FTC-06 were refused as STL because their display meshes folded over. Three causes, each fixed where it arises:

- **Triangles standing on edge.** Three samples of one boundary edge can form a triangle at right angles to the face. `UprightEars` flips its inner side before the face is joined to its neighbours.
- **B-spline samples almost on top of each other.** `CurveSampler` drops presentation samples closer than a twentieth of the chord tolerance and always keeps the ends.
- **Triangles of zero height in a chart.** Dropping them left the mesh open along their long side. `EdgeBoundTessellator` now splits the triangle on the other side of it, and checks that the finished face is bounded by exactly its rings.

All 16 NIST parts with a B-rep give a closed mesh: 5 through the charted mesher, 11 through the welded display mesh. `NistMeshExportTests` covers FTC-06 and STC-07 in the `Slow` lane and every part in `Release`.
