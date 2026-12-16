# Wound wire display meshes

`EditableV8.Tests.PhysicalEngineUsesInterfacePlacementAndDimensionalFits`
failed whenever other tests ran in parallel: the compressed valve spring's
display mesh exceeded the bounded tessellation budget (about 5 s; 5296 ms
measured). Commit 9474a207 failed identically, so the cause predates the USD
work.

## Cause

A wound wire is four B-spline faces, each a quarter of the wire around and the
whole helix along: 340 mm by 1.57 mm for the V8 spring. The assembly exporter
first offers spline bodies to `RectangularSplineDisplayTessellator`, which used
one sample count for both directions of a face, doubling it up to
`MaximumSegments` (64 in the exporter's bounded options). At 64 samples along a
six-turn helix each cell turns 34 degrees, so every spring was refused and fell
to the general edge-bound mesher with the assembly preset (5 degrees, 5–10 µm
chord): 70,292 triangles in about 1.2 s on an idle machine, over 5 s on a
loaded one.

## Change

When the square search fails, an anisotropic search runs. Opposite sides of a
face share a sample count, so edges form classes that neighbouring faces agree
on. A cell that fails the chord or angle test doubles the class of the
direction that failed. The per-face budget is `MaximumSegments` squared cells.
Bodies the square search accepts keep their exact output.

## Evidence

- V8 spring (pitch 4.5 mm) through `AssemblyDisplayMeshExporter.PrepareDefinition`:
  `StructuredSpline`, 18,528 triangles, 340 ms warm. Before: refused by the
  structured lane, then 70,292 triangles from the general mesher.
- The EditableV8 test passed twice with Core tests running in parallel; it had
  failed twice under the same load.
- `WoundWireDisplayMeshTests`: the canonical helix meshes through the
  structured lane, closed, with outward winding and an enclosed volume within
  2% of the wire's analytic volume.
- Existing structured-lane tests (`AssemblyUsdExportTests`,
  `GuitarSurfacingWitnessTests`) pass unchanged.

## Lane

`python3 scripts/test-lane.py affected --include-slow` : 20 projects, 0 failed, 872 s (`--jobs 2`). EditableV8 4/4 under the same concurrent load that failed it before.
