# Narrow slits in FEA stay open

26 December 2026. Workplan 8d. Found while reading FieldCraft (`fea-fieldcraft-research.md`).

A cell that held both sides of a slit solved it as solid, and so did two cells whose shared face lay in one. The method is
Hansbo and Hansbo (2004), which FieldCraft also uses. No code was taken: theirs works from triangles, ours from the exact surfaces.

## What it does

- `CellPieces` finds the separate pieces of material in a cut cell. 75 lines are run through the cell, and the exact surfaces
  say where each enters and leaves material, so the width of the slit does not matter. Two stretches are one piece when a
  straight way between them stays in material. A cell that at most one flat face reaches is skipped.
- `PieceMap` links pieces through the faces of cells where material goes on, and gives a node one copy for each side of a gap.
  Sliver aggregation, hanging nodes, stress averaging, supports and loads follow the links.
- A round void is not a slit. Its two sides are kept together when the material meets again within half a cell. The first
  version lacked this: on `inline-step-cantilever` the hole is tangent to a grid corner, the study took twice as long and ended
  unresolved.
- If a part of the body hangs on nothing after this, it is joined again and `fea-gap-joined` says so.
- Linear cells do not take part. They give the warning `fea-gap-closed`.

## Measured

Largest displacement in mm, one uniform lattice each:

| Part | Lattice | Before | After | Lattice with cells inside the slit |
| --- | --- | --- | --- | --- |
| Fork, 1 mm slit | 24 x 8 x 4 | 0.00611 | 0.0391 | 0.0394 |
| Fork, 1 mm slit on a cell side | 24 x 20 x 4 | 0.00652 | 0.0394 | 0.0394 |
| Fork, 0.2 mm slit | 24 x 8 x 4 | 0.0060 (study) | 0.0349 | none |
| Fork turned 30 degrees, 1 mm | 24 x 18 x 4 | 0.00608 | 0.0355 | 0.0394 (unturned) |
| Split hub, 2 mm slit | 10 x 8 x 2 | 0.00107 | 0.0121 | 0.0123 (old and new agree in all digits) |
| Folded strip, 0.3 mm gap | 16 x 2 x 4 | 0.000022 | 0.140 | none; the study gives 0.176, a leaf alone 0.160 |

The turned fork reaches 0.0396 in the study. The nine single-part fixtures give the same results as before.
Studies of parts with sharp slit ends report `unresolved`, as they should: the stress there has no finite value.

## Limits

- Where a slit ends inside a cell, that cell still holds both sides, so a coarse lattice reads stiff: by a tenth or less for most cases above, by a fifth for the turned fork on 14 x 11 x 3. The study refines there.
- Near a spline surface the lines are sampled at 16 points, so a slit thinner than that between spline faces can be missed.

Tests: `NarrowGapTests`. Lane: `affected --include-slow`, 15 projects, 0 failed.
