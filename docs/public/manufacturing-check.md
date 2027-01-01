# Check a part for manufacture

`aetheris check` holds one solid against the limits of machining, sheet metal,
molding and additive manufacture. It reads STEP from any CAD system, or Firmament.

```powershell
aetheris check bracket.step --process machining
aetheris check bracket.step --shop shop.firmament --json
```

Each rule prints one line: the limit, where the limit came from, how many places
were measured and the worst of them. Places outside the limit follow, named as the
[drawing](drawings.md) names them, such as `H3.2` or `FLAT Z 10`, with coordinates
from the same zero.

- `ok`: every place measured is inside the limit.
- `WARN` and `FAIL`: at least one place is outside. A warning can be made with
  care or a changed setup. A failure cannot be made as drawn.
- `NotMeasured`: the file does not hold what the rule needs. This is not a pass.

`--require-clean` exits with 2 if anything is outside its limit, for use in a build.

## Your shop's limits

Without a shop file the limits are common starting values, marked `default`. They
are not your shop's. State your own as a policy and pass it with `--shop`:

```firmament
Concept CncManufacturingPolicy {
  MaximumHoleDepthRatio: Float
  MinimumToolRadius: Length
}
Concept Struct NightShift: CncManufacturingPolicy {
  MaximumHoleDepthRatio: 15.0
  MinimumToolRadius: 2.5mm
}
```

`CncManufacturingPolicy`, `SheetMetalManufacturingPolicy`,
`MoldingManufacturingPolicy`, `AdditiveManufacturingPolicy` and
`FdmManufacturingPolicy` are read. A limit the file leaves out keeps its default, and
the report says so. `aetheris check --limits` lists every name with its default.

## What each process needs

- **Machining** assumes three axes. It does not choose the setups or check that a
  fixture can hold the part. Use [CNC review](firmament/cnc.md) for that.
- **Sheet metal** applies only to a part of one thickness.
- **Molding** needs the opening direction (`--pull +Z`) and takes wall and draft
  limits from the resin (`--material ABS`).
- **Additive** needs the build direction (`--build +Z`) for overhangs.

Tolerances and surface finishes are checked when the file states them as
[semantic PMI](firmament/pmi.md). A part that passes still needs a process
engineer: cost, distortion, clamping and inspection are outside this check.
