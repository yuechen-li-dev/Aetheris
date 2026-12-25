# Flat faces as graded cells

An ear-clipped flat face has no vertices but its outline's. Every sample of every bore is joined to something far away, so the face is a web of slivers. `FlatFaceCells` remeshes the flat faces of a finished mesh.

## Two policies, one mesher

The viewport and a mesh file want different things. A flat face shades the same whatever its triangles are, so the viewport needs only enough of them to clear the web. A file's reader uses the cells. Each path states its own `FlatFaceMeshing`:

| | `Outline` | `Display` | `MeshFile` |
| --- | --- | --- | --- |
| Used by | measurement, drawings, edge lines | viewport, GLB | STL, OBJ, USD |
| Rows beside a curve | none | each 4 times coarser | each 2 times coarser |
| Growth with distance | | 1.5 | 1 |

`DisplayTessellationOptions.ForViewport` and `ForMeshFile` set it. STL and OBJ usually come from a `SurfaceMeshDocument`; `SurfaceMeshIrTessellator.WithFlatCells` gives that document the same cells and returns it unchanged if the result would not be a closed outward shell. USD meshes each definition again through `AssemblyDisplayMeshExporter.ForMeshFile`.

## Method

1. The outline keeps its positions, so neighbours still meet. A straight edge between two flat faces may gain samples; both faces compute the same ones from the outlines as they came.
2. Rows of corners follow each sampled curve, each coarser than the last.
3. A quadtree along the face's main direction fills the rest. Its size at a point is the length of an outline segment plus growth times the distance to it, at its smallest.
4. Lawson flips keep the triangulation Delaunay as corners go in. Triangles are then paired into quads.

A face with eight or fewer outline vertices gains no corners of its own.

## Viewport, flat faces

| Part | Triangles, outline | Display | Mesh-file cells | Under 5 degrees, outline | Display | Mesh-file cells |
| --- | --- | --- | --- | --- | --- | --- |
| FTC-09 | 5,668 | 10,896 | 22,124 | 93.7% | 1.5% | 0.0% |
| CTC-02 | 8,129 | 14,461 | 34,279 | 82.7% | 4.4% | 1.1% |
| CTC-03 | 3,216 | 5,346 | 11,358 | 88.2% | 5.0% | 1.7% |
| FTC-10 | 4,545 | 6,993 | 12,819 | 75.8% | 2.4% | 1.4% |

Coarser cells in the open made little difference to the count. The rows beside the bores are most of it, which is why the display policy changes their ratio.

The size lookup now visits the nearer half of its tree first, which made the pass about four times faster under the profiler. With the display policy it adds 30 to 100 ms on these four parts, against 0.6 to 3.2 s of tessellation.

## Mesh export

The five NIST files that the charted route covers, and that stay closed: 188,614 triangles become 242,404. Flat triangles under 5 degrees fall from 23,525 to 271. All stay watertight, with the same signed volume to the four decimals compared.

Three other NIST files cannot be exported as STL, before or after this change: STC-07, FTC-06 and FTC-08 `-tg`. STC-07 and FTC-06 fold over at small sphere corners. See [curved-face-meshing.md](curved-face-meshing.md) for two that now can.

## Folded faces

At least 25 flat faces, in five of the NIST parts, overlapped themselves. Their slivers were so thin that `DisplayEdgeConformer`, moving a boundary vertex by microns, turned some over. The pass triangulates those again from the conformed outline.

## Limits

- USD carries triangles, not the quads.
- A prism plan's caps are meshed without their side walls, so a straight rim edge gains no samples there.
