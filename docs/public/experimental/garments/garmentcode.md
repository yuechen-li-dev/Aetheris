# Starting from GarmentCode sewing patterns

> **Experimental.** Garment work is research, not part of the supported product. Its APIs, syntax and results may change or be withdrawn. See [experimental modules](../README.md).

Garment authoring can begin with an actual programmed sewing pattern rather
than an approximate garment silhouette. Aetheris imports resolved GarmentCode
JSON into ordinary `schema Garment` source: pure profile `Feature`s, arranged
`Panel`s and explicit `Interface<Stitch>` declarations. The existing profile
resolver, analytic seam inspector, panel mesher and cloth solver retain authority.
There is no Python dependency in the application runtime.

Credit: Maria Korosteleva and Olga Sorkine-Hornung,
[*GarmentCode: Programming Parametric Sewing Patterns*](https://igl.ethz.ch/projects/garmentcode/),
SIGGRAPH Asia 2023. The [upstream code](https://github.com/maria-korosteleva/GarmentCode)
is MIT licensed. See `THIRD_PARTY_NOTICES.md` and the complete preserved license
in `fixtures/Canonical/Garment/GarmentCode/LICENSE.txt`.

## Import, inspect, modify

```powershell
dotnet Aetheris.CLI/bin/Release/net10.0/aetheris.dll garment import-garmentcode `
  fixtures/Canonical/Garment/GarmentCode/dress.json `
  --out-dir artifacts/local/garment/imported-dress --json

dotnet Aetheris.CLI/bin/Release/net10.0/aetheris.dll garment inspect `
  artifacts/local/garment/imported-dress/garment.firmament `
  --json
```

Import emits `garment.firmament`, the retained `specification.json`, an analytic
`patterns.svg` preview and `import-evidence.json`. It does **not** claim to mesh,
simulate or fit a new figure. Evidence records the input hash, original panel
names, edge-index mapping, boundary reversals and measured seam lengths.
Keep the original specification's license with imported derivatives.

The importer admits resolved relative curves, explicit units and panel transforms,
one closed loop per panel, line/circular/quadratic/cubic edges and two-sided
stitches. Quadratic curves are elevated exactly to cubic Beziers. Circular
arcs retain radius, side and major/minor selection. Unsupported curves, unresolved
parameter programs, invalid references and reused seam spans stop with diagnostics.

The source's local XY coordinates remain the flat material pattern. Upstream
Y-up placement maps to Aetheris Z-up; Euler rotation order is retained. Clockwise
loops are normalized to Firmament's counterclockwise outer boundary and seam
correspondence is adjusted by the same reversal parity. `right_wrong` stitches
retain their upstream same-direction pairing. Numeric edge IDs remain in the
names even when semantic armhole/collar labels are present.

Upstream JSON does not carry Aetheris fabric properties or a material grain
direction. The generated source exposes **Aetheris defaults** explicitly for
review and replacement. Upstream unequal seam lengths become an explicit
measured `ease` value; mismatches above Aetheris's 25% budget are rejected.
Analytic cut lengths govern admission. Polygonal chord errors during meshing
do not redefine authored ease.

## Known templates

`fixtures/Canonical/Garment/garmentcode-dress.firmament` is the imported
non-fitted `Shirt` block with sleeves disabled and upstream length multiplier
2.2. It has four half-torso panels and six seams, with real curved armholes
and different front/back collar cuts. `GarmentCode/shirt.json` retains the
original sleeved shirt control with eight panels and sixteen seams.

`garmentcode-dress-template.firmament` adds a native `hemDrop: Length` parameter
to those same pure profile recipes:

```firmament
Feature left_ftorsoCut = left_ftorsoPattern(hemDrop: 100mm);
```

Apply the same adjustment to all four cuts. Zero produces the same compiled
cloth as the reference import; a positive value lowers the hem without changing
armhole, collar or shoulder construction. Existing profile deltas remain the
owner for other named-span edits. This is a resolved starter block, **not** a
port of the entire upstream measurement-driven configurator.

## Reproduce the research controls

The external checkout is pinned to
`d449629979028123a5c4dc9e732a2ec19b7fce31`.
`scripts/research-garmentcode.py --upstream <checkout> --out-dir <ignored-directory>`
calls the real upstream `Shirt` program and its SVG/JSON exporter. The checked-in
designs, measurement YAML, provenance and independently sampled curve oracles
document the inputs. Canonical presentation ordering makes generated JSON repeat
byte-for-byte despite upstream component discovery using a Python set.

Pattern-only Python dependencies used in the isolated research venv:
`numpy<2`, `pyyaml`, `scipy`, `svgwrite`, `svgpathtools`, `psutil`, `matplotlib`,
`CairoSVG`. The venv and checkout remain under `artifacts/local/garment/research/`.

An imported pattern has no `Drape` yet. Add one with a figure and poses, then run `aetheris garment fit`; see
[fitting a garment](fit.md). The panels keep their upstream placement, which was made for another body.
