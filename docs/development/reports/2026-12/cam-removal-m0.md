# CAM M0 · Compose removal regions

A FrictionLab experiment recovers the material to clear in each constant XY section. It takes the blank as an input. The part's Base ends at 14 mm, while its boss reaches 28 mm. A Base alone cannot describe stock.

```sh
dotnet run -c Release --project Aetheris.Firmament.FrictionLab -- cam-removal fixtures/Canonical/PMI/showcase-bearing-mount.firmament 140 100 0 32 artifacts/local/cam-m0
```

Arguments after the file are width, depth, bottom Z, top Z (mm), then the output directory. XY is centered at the world origin. Open `removal.html` to highlight features or inspect `removal.json` for band areas, volumes, line/arc paths in model coordinates, operation names and feature IDs. The in-process result retains the actual section regions. The order is spatial, with the highest band first.

## Bearing mount

The V2 binding and normalized section stack supply nine features. The planar arrangement subtracts each set of retained regions from the blank. One counterbore feature owns two operations. Only surviving boundaries contribute, so the wide seat and shaft never double count material.

| Z limits (mm) | Regions | Removal (mm³) | Interpretation |
|---|---:|---:|---|
| 32 to 28 | 1 | 56,000.00 | Blank above the part |
| 28 to 14 | 2 | 180,034.43 | Preserve the hub ring and open its bore |
| 14 to 8 | 8 | 25,876.78 | Exterior, pockets, four seats and bore |
| 8 to 7.5 | 6 | 1,530.13 | The seats extend below the pocket floors |
| 7.5 to 0 | 6 | 21,127.35 | Exterior, four shafts and bore |

Compose removes 284,568.690821 mm³. The final STEP boundary integral gives 163,212.642512 mm³ retained. FreeCAD read one valid closed solid with 48 faces and the same volume within 0.000001 mm³. Intersecting that STEP with one box per band through `tools/Aetheris.FreeCad/worker.py` isolated the full 218.666667 mm³ difference to Z 8–14. The sole post-stack receipt is `perimeterBreak`. Its 1 mm chamfer removes the integral of 440t − 4t² from t = 0 to 1, where t is height above Z 13. A net volume check alone cannot prove shape equality.

The CLI initially returned zero loops at Z 21. Sorted atan2 endpoints across ±π turned quarter cylinders into 270° arcs. Matching the direct and wrapped spans to the circular trim restored two hub loops and eight pocket-band loops. Reproduce with `aetheris analyze section mount.step --xy --offset 21 --json` after building the fixture to `mount.step`.

## Limits and checks

The vertical visibility calculation intersects the open regions of all higher bands. The mount has zero shadow volume. The underside pocket has 0.5 mm³ blocked and the overhanging tab has 6.5 mm³ blocked. This is a point test. Tool radius, entry, holders, workholding, finish allowances, tolerances and sequencing remain open. World +Z, constant line/arc sections and a verifiable STEP volume are required. Varying sections such as countersinks reject. Downstream work needs separate finish obligations alongside the slab regions.

Validation used the Release fast lane scoped to Aetheris.CLI.Tests and Aetheris.FrictionLab.Tests, plus a browser check of feature selection, reset and narrow layout. No changes to the Mechanical model or its compiler were required.
