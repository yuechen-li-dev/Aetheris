# Display mesh closed shells: three parts

STL and OBJ fall back to the welded display mesh when SurfaceMeshIR does not chart a face
(`DisplayClosedMesh`). Three parts still failed that weld. Each had a different cause, and each is fixed at its source;
none is patched after the fact.

| Part | Faces | Cause | Fix |
| --- | --- | --- | --- |
| `hollow-loft-twist` | seam strips 5, 10 (ruled B-spline, 1 × 50 mm, twisted) | Edge-bound refinement split interior edges whose midpoint lay on the chart boundary of the thin strip. Later midpoints stacked on the same point: up to ten vertices at one position, T-junctions against the neighbours. | `EdgeBoundMesh.Split` refuses a split whose halves would be slivers in the chart. |
| `nist-ftc11-passthrough` | plane 1 (lettering) | Lettering holes whose stroke ends lie on one line: the hole-bridging triangle side ran straight past two loop vertices. | Planar multi-loop patches split triangle sides at loop vertices that lie on them, dropping the zero-area slivers that had closed those sides (`SplitAtLoopVerticesOnSides`). |
| | torus 8 / plane 1 | The conformer matched torus 8's seam cut (not an edge, but within tolerance of the inner circle where it leaves it) to that circle, and inserted seam samples into plane 1. | `DisplayEdgeConformer.MatchBoundary` skips segments that run both ways at the same positions: a seam cut. |
| | torus 4 | The ring chart took the band between its two circles the long way round the tube: its v range straddled the projection's ±π cut. Wound opposite to both neighbours. | `Ring` tries both bands on a v-periodic surface; `Emit` checks loop direction against the face sense for every chart on a closed surface. |
| `hexbolt-showcase` | maker-mark walls (linear extrusions) | B-rep fault, not tessellation: `PrismaticSectionStackCompiler` set extrusion walls same-sense regardless of loop direction. The font outlines run clockwise, so every glyph wall faced into its letter. | Wall sense and plane normals follow `MaterialOnLeft` for lines, arcs and Béziers. |

Also kept from the investigation: the edge-bound mesh is rejected unless it still tiles the chart once (`TilesOnce`),
and a B-spline chart point lifted outside the surface's domain rejects it (`EdgeBoundSurface.Domain`). The general paths
then mesh the face. Planar multi-loop patches that don't tile their region once fall back to earcut.

Evidence: `ProductArtifactExportTests.TheDisplayMeshOfAPartWeldsIntoAClosedOutwardShell` builds all three from
`fixtures/` and requires `DisplayClosedMesh.TryBuild` to succeed. Before: 18 coincident-vertex groups on loft face 5,
100 bad directed edges on ftc11, 958 on the bolt. After: 0, 0, 0.

Verdict: success. The bolt fix changes exported STEP: maker-mark walls now face outward.
