# CAM operation coverage and dependencies

2026-12-14 · [Bearing mount job](../../../../fixtures/Canonical/CNC/bearing-mount.firmament) · [CNC review guide](../../../public/firmament/cnc.md)

**Verdict.** The unmodified mount compiles for review with three path groups and zero planner refusals. Strict validation and strict build reject it with `cnc-incomplete`. The review identifies 12 missing operations and three blocked paths. Posting is disabled.

## What depends on what

| Group | Operation | Direct prerequisite |
| --- | --- | --- |
| 1 | Face top | None |
| 2 | Clear around hub, cut central bore | Top face for each |
| 3 | Both pockets, outside profile, four mounting shafts | Hub clearing for each |
| 4 | Four seats | Matching shaft |
| 4 | Perimeter chamfer | Outside profile |

The compiler intersects each entry footprint with removals immediately above. The bore opens on the hub top, so the cleared annulus is irrelevant to its entry. Each seat follows its core by process choice. The chamfer depends on its authored profile. These constraints leave tool order, workholding, breakthrough and part release open.

All 23 regions in five bands have volume owners. The shaft share includes the core of every wider seat disk. The annulus gets the balance. Summed shares give 284,568.69 mm³. The separate chamfer receipt accompanies a 218.67 mm³ net STEP difference. The paths represent 182,227.75 of 284,787.36 mm³ by nominal geometry. Neither this ratio nor a scalar volume comparison proves a finished part.

The chamfer route now returns the semantic PMI it already emitted. The review retains three datums, 18 dimensions, two hole callouts, five geometric controls and nine notes. The Ø22 +0.021/−0 bore tolerance, surface finish and general edge treatment remain inspection and process obligations.

## Checks

- A 28 mm pre-faced blank makes hub clearing and both pockets planned. Eleven operations still lack paths.
- A 2 mm underside allowance needs another setup. No top-side path can satisfy it.
- A [single pocket](../../../../fixtures/Canonical/CNC/pocket-plate.firmament) in a matching 140 × 100 × 14 blank passes strict coverage with posting disabled.
- Shifted origins preserve IDs and dependencies. Refused tool choices retain diagnostics and receive no path credit.
- Chrome opened the generated review, followed dependencies, highlighted the two seat bands, displayed finish notes, reselected the setup and checked the panel width at 390 px.
- Normal and strict builds produced byte-identical `job.json` files with exit codes 0 and 1 respectively.
- Scoped Release fast lane passed 3,325 tests across CLI, FrictionLab and Firmament Language, Profile, Pmi and EdgeFinish. Slow and corpus tests were excluded.

Next, use a small counterbored plate to connect facing, drilling and seat cutting to an ordered motion stream with explicit support and exit conditions.
