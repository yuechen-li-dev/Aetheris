# Text views of the stages before STEP

`aetheris inspect part.firmament --ir feature,stack,brep|all` prints the bound
composition, its section stack and the exact B-rep as text. The composition is
the one the build bound (`RuntimeComposition`), so a `Box` with `Modify` holes
prints the same stages as the equivalent `Compose`. `inspect-compose` reads
Compose source only and rejects that Box with `compose-source-missing-compose`.
The printer lives in `Aetheris.Kernel.Firmament.Analysis.FirmamentIrText`, so
the web runtime can reuse it.

## Evidence

- `inspection-block.firmament`: one slab z=[0, 12] with a Ø6 circular hole;
  stack volume 28460.707993412 mm³ (60 × 40 × 12 − 108π); B-rep 7 faces,
  15 edges, 10 vertices, pcurves on 0 of 30 coedges. Hole wall, caps and sides
  carry their selectors (`face(Mount.Wall)`, `face(+Z)`, `face(-Y)`).
- A Box and the equivalent Compose produce identical surfaces, curves and
  topology. Only the semantic labels differ.
- `hole-waist` (region composition) and two revolves print a no-stack notice
  and their B-rep only.
- Output is identical across runs.

## Findings

- **Compose side faces expose synthetic selectors.** In the Compose form of the
  plate, side faces read
  `face(Plate.Side("profile:__Boundary2Value_Outline__Boundary.Outer.Bottom"))`.
  The Box form gives `face(-Y)`. The `Bottom` there is the 2D profile's −Y edge,
  not the 3D bottom cap, which is `face(Blank.Bottom)`. An agent copying the
  selector gets an internal name, and the word collides with a different face.
- Compose caps report role `Unknown` where the Box route reports `BoxFace`.
- Seam edges and vertices have no semantic identity on either route.

## Lane

`python3 scripts/test-lane.py affected`: 13 projects, 0 failures.
