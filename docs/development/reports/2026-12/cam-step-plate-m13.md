# STEP plate recovery and revision replay

The [demo ladder](../../proposals/cam-shop-demo.md) starts with a deliberately small family. The
[CLI walkthrough](../../../public/firmament/cnc.md#start-from-a-supplier-step) uses a
[drill plate](../../../../fixtures/Canonical/CNC/step-drill-plate.firmament). The planner receives
only the exported STEP, the new InlineStep wrapper and the example shop.

## What the compiler checks

[StepPlateRecovery](../../../../Aetheris.Kernel.Firmament/Cnc/StepPlateRecovery.cs)
requires a pinned, qualified single solid. It classifies all six outer planes,
groups inward cylinder and cone patches by axis, height and radius, checks the
two rim sweeps and consumes each counterbore shoulder. The resulting typed
operations enter the existing section compiler. For each band the compiler
subtracts the retained section from the blank. It integrates the added conical
void beyond the shaft separately.

Volume has to agree across the recovered sections, input boundary and re-export.
The final stock check reads the imported boundary. Renumbering inferred holes
does not match them across revisions. The evidence includes the STEP pin and
source wall entities for each revision.

## Independent specimen

The second example came from FreeCAD 1.0 with Open CASCADE 7.8. It changes the
outline, thickness, Z limits and mounting position from the Firmament example.
The following reproduces the two inputs in FreeCAD's Python environment.
Use a fresh working folder under `artifacts/local/`.

```python
import FreeCAD as App, Part, os

v = App.Vector
for revision, x in [("A", -19), ("B", -11)]:
    plate = Part.makeBox(68, 40, 11, v(-34, -20, -2))
    for cx, cy in [(x, 5), (0, -5), (20, 5)]:
        plate = plate.cut(Part.makeCylinder(3, 15, v(cx, cy, -4)))
    plate = plate.cut(Part.makeCylinder(5, 5, v(0, -5, 6)))
    plate = plate.cut(Part.makeCone(3, 6, 3, v(20, 5, 6)))
    assert plate.isValid()
    print(revision, plate.Volume)
    plate.exportStep(os.path.abspath(f"freecad-{revision}.step"))
```

With `shop.firmament` from the CNC examples, run the following in that folder.
Repeat the first three commands with B in place of A. The last command must fail.

```sh
aetheris cnc-setup freecad-A.step --shop shop.firmament --output A
aetheris lock A/review.firmament
aetheris build A/review.firmament --post linuxcnc --output A/post
aetheris validate B/review.firmament --replay-nc A/post/program.ngc --json
```

| Check | A and B |
| --- | ---: |
| FreeCAD volume | 28,723.053199 mm³ |
| Recovered section volume | 28,723.053199 mm³ |
| Blank minus product | 18,700.946801 mm³ |
| Operations | 7 |
| Controller events | 112 |
| Verified stock columns at 0.1 mm pitch | 364,800 |

The Windows CLI and Node-hosted WebAssembly SDK both verified both jobs.
[LinuxCNC rs274](../../../../scripts/qualify-cnc-linuxcnc.py) reached
`PROGRAM_END` for each. The largest position discrepancy against the printed
trace was 0.00001815 mm. Replaying A on B failed at line 35, event 26,
`Shaft/Hole1 / Drill`, because the work position differed by 8 mm. The
[regression](../../../../Aetheris.CLI.Tests/CncAutomaticSetupTests.cs) also
replays old motion directly against the revised stock target so the controller
comparison cannot mask a missed cut.

## Controls and test scope

Two additional FreeCAD solids passed planning. A plain plate required facing
and profiling. A plate cut with a cylinder directed downwards from above
added one shaft operation. A backside seat, cross drill, rectangular pocket
and edge breakout all refused before creating a draft. The backside seat
now suggests a flip or another setup. A blind drill point from the Firmament
fixture explains why the through cycle is unsuitable.

The Windows Release build and `affected --include-slow` ran across 23 projects
with 8,574 passes and no skips. After refining the refusal messages, the
171 CLI CNC tests passed again, including the added underside-seat check.
The SDK replay used the Release browser WASM build hosted in Node. The Helios
UI and a physical machine were outside this run.

## Boundary

This demonstrates plane, cylinder and cone removal for separate +Z through
holes on rectangular stock. Split outer planes, pockets, side openings, blind
bottoms, tilted parts, arbitrary intersections and multi-solid inputs are
outside the claim. The simulated setup still uses an assumed bonded pad.
The interpreter uses synthetic tool lengths. Neither check measures real
workholding, machine motion or cutting accuracy.
