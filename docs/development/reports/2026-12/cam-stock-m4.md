# CAM M4 · Replay against the reimported STEP

An internally consistent plate plan drilled the hole at X −6 instead of X +6. Its motion checks passed and it removed the same volume. Replaying it against the original STEP reported both a gouge at negative X and residual material at positive X. This is the regression to keep if the planner or simulator changes.

## Reproduce

```sh
aetheris build fixtures/Canonical/CNC/plate-cycle.firmament --require-verified --output artifacts/local/cam-m4/plate-cycle
aetheris build fixtures/Canonical/CNC/bearing-mount-production.firmament --require-verified --output artifacts/local/cam-m4/bearing-mount-production
```

| Job | Events | Passes | Columns | STEP removal (mm³) | Sweep estimate (mm³) | Bounded removal (mm³) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Plate | 180 | 3 | 153,600 | 2,121.40 | 2,122.16 | 2,101.68 to 2,140.96 |
| Mount | 2,235 | 22 | 1,400,000 | 284,787.36 | 284,788.74 | 283,679.44 to 285,901.44 |

Both passed. The locked mount build reproduced the normal job JSON byte for byte. The mount's nominal removal differed by 1.38 mm³. The much wider interval comes from the cells near walls and slopes. The last pass took out an estimated 218.66 mm³ along the chamfer.

## Evidence and limits

The kernel checks the supplied events, carrying one CIR blank through all passes. An expanded and contracted sweep bound the remaining height in each cell. The target uses the reimported boundary, independent of the CAM regions. Scanline crossings of straight and circular trims select the relevant upward plane at each sample. The [CNC guide](../../../public/firmament/cnc.md) describes the 0.1 mm grid, 0.213 mm XY comparison radius and numerical Z tolerance. This is a local envelope check. It cannot establish a 21 µm bore tolerance.

Two false alarms during development became useful checks. Vertical withdrawal through an empty column still needs backing clearance. At mount event 2,208 the corner arc's bounding box overlaps the bonded pad. Subdivision bounds the distance along the arc and proves the cutter clears the pad.

Negative controls include a 1 mm seat shift, an omitted seat cut, excess depth, absent relief, short stickout and flutes, a low rapid traverse and restricted Z travel. A 0.1 mm registration error matched the neighboring center samples but exceeded the cell bounds. Strict verification refused it as inconclusive.

A plate origin moved to the lower blank corner preserved the removal estimate. Missing travel gave an inconclusive result and an unpaired limit failed binding. A Z minimum of −12 mm stopped the plate at event 172, where the drill tip reached −13.28 mm. Chrome exercised review playback, pass changes, the support overlay and the incomplete job at desktop and phone widths. The narrow layout also showed both refusal types.

The scoped Release fast lane passed 3,361 tests including nine new verification cases. This covers CLI, FrictionLab and the Firmament Language, Profile, Pmi and EdgeFinish suites. Slow and corpus tests were excluded.

Only one +Z setup is qualified. Multiple setup frames cannot pass. The travel boxes in the examples are illustrative. Physical loads, bond strength, machine kinematics and controller output remain outside this check. Posting remains disabled.
