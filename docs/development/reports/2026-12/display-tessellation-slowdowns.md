# Display tessellation slowdowns found by the browser tests

Found while timing Helios browser tests: the schema's Helix entry (a one-turn coil of 2 mm wire) took 152 s to
build in a browser Worker on the development runtime (interpreted .NET WebAssembly), 146 s of it in
`tessellation.faces`. Natively the same build tessellates in about 1 s at viewport quality (18,036 triangles).

## Cause

`EdgeBoundMesh.Refine` tests every interior edge midpoint and every interior triangle centroid on each pass (up to 40
passes) with `Lift`, which evaluates the surface point and its normal. The tests read only the point. On a B-spline
face the normal is a central difference, four more evaluations, so 80 % of each test's work was discarded, and an
edge or triangle that passed one pass was evaluated again on the next.

Counted with a temporary counter on `BSplineSurfaceWithKnots.Evaluate`, the Helix took 1,238,471 surface
evaluations, about 130 for each vertex of the result.

## Change

The refinement tests call `Probe`, which evaluates only the point and keeps it by chart point for the life of the
mesh. The chart's normalisation (`unit`, `shift`) is fixed before refinement starts, so a kept point is the value a
fresh evaluation would return. Splits and relaxation still use `Lift`.

## Measurements (native, Release, Helix entry, viewport options)

| | Surface evaluations | Tessellation, warm |
| --- | ---: | ---: |
| Before | 1,201,331 | 1,004 ms |
| After | 203,373 | 244 ms |

The mesh (positions, normals and indices of every face) hashes identically before and after
(`4933D2344F51C508`). The interpreted runtime pays per evaluation, so its gain is close to the evaluation ratio.

## Extruded ellipse sides

The IntelliDraft ellipse test timed out the same way: the drawn ellipse, extruded 6 mm, meshed its side with
102,592 triangles (and its caps with 606 each, from the side's subdivisions conformed onto the shared edges). The
side went through the general trimmed-surface path, which splits the straight ruling direction as often as the
curved one. It is now meshed like a cylinder's side: one row of quads on the rims' own edge samples
(`TryTessellateEllipticExtrusionBand`), for whole rims with at most a seam; partial sides keep the general path.
The same part now meshes with 396 triangles (200 side, 98 per cap) in 37 ms instead of 103,804 in 582 ms natively.
`EllipticExtrusionBandTests` checks the band and that every side vertex is a cap vertex.

## Left

- The remaining evaluations are mostly `Lift` normals on new and relaxed vertices: four evaluations each for a
  central difference. An analytic derivative would cut them by three quarters but changes normals in the last bits.
- The development runtime is interpreted: a geometry-heavy build is 20–150× slower there than native. The SDK's Vite
  plugin can now run the dev server's Workers on the AOT runtime (`aetherisCad({ aotWorker: true })` or
  `AETHERIS_DEV_AOT=1`) when the AOT package is installed. The AOT publish's clang step for
  `Aetheris.Kernel.Firmament` needs more than 5.4 GB, so the package could not be built in the 2-core, 8 GB sandbox
  used here; the plugin path was checked with the development runtime copied into the AOT folder.
