# Flat faces as graded cells (experimental)

An ear-clipped flat face has no vertices but its outline's. Every sample of every bore is joined to something far away, so the face is a web of slivers. `FlatFaceCells` remeshes the flat faces of a finished presentation mesh. It is off by default: `DisplayTessellationOptions.FlatCells`.

## Method

1. The outline keeps its positions, so neighbours still meet. A straight edge between two flat faces may gain samples; both faces compute the same ones from the outlines as they came.
2. Rows of corners follow each sampled curve, each row twice as coarse as the last.
3. A quadtree along the face's main direction fills the rest. Its size at a point is the length of an outline segment plus the distance to it, at its smallest.
4. Lawson flips keep the triangulation Delaunay as corners go in. Triangles are then paired into quads, about two thirds of them.

A face with eight or fewer outline vertices gains no corners of its own.

## Measured

Bearing mount and 16 NIST parts, viewport options, flat faces only unless noted.

| | Today | Edge flips only | Cells |
| --- | --- | --- | --- |
| Triangles with an angle under 5 degrees | 81% | 68% | 1.2% |
| Widest fan, FTC-09 | 190 | 30 | 10 |
| Flat triangles | 63,632 | 63,632 | 230,950 |
| All triangles | 628,483 | 628,483 | 795,801 |

The number of open edges matches the current mesh on every part. The pass took 4.2 s against 5.9 s for the tessellation itself; FTC-09 alone takes 0.7 s.

## Folded faces

At least 25 flat faces, in the five parts checked, overlap themselves today. Their slivers are so thin that `DisplayEdgeConformer`, moving a boundary vertex by microns, turns some over. The pass triangulates those again from the conformed outline. On CTC-02 the summed area falls by 48 mm2, the part that was covered twice.

## Not done

- SurfaceMeshIR has its own planar path, which STL export uses first. It is unchanged.
- Speed on faces with many holes.
