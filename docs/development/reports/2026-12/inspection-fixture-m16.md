# M16 · Inspection nest from semantic PMI

[Shop demo plan](../../proposals/cam-shop-demo.md) · [CLI walkthrough](../../../public/firmament/cnc.md#generate-an-inspection-nest) · [Bearing mount](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)

## Start with the underside

The bearing mount needs a check on the same face used for support. Put the part on a solid plate and datum A, mounting-face flatness and thickness lose access from below. The generated 154 × 114 × 10 mm plate has three Ø6 pads with 18 mm lift and three Ø6 stops extending 4 mm above the underside. An indexed horizontal stylus can enter the space below the part. The proposal assumes maintained contact under preload. There is no modeled clamp.

| Datum | Nominal contact coordinates in part XY, mm | Additional constraints | Cumulative rank |
| --- | --- | --- | ---: |
| A | (−39, −27), (39, −27), (0, 27) | Tz, Rx, Ry | 3 |
| B | (−65, −24.3), (−65, 24.3) | Tx, Rz | 5 |
| C | (0, −45) | Ty | 6 |

The location check reads the compiled fixture. A circular pad must sit entirely on material. A side stop must be tangent to its datum and extend into the straight wall height. Each valid contact supplies a row of the rigid motion constraint matrix, with normal **n** and moment arm **r** giving [**n**, **r** × **n**]. The footprint center must lie inside the pad triangle. This is a geometric check. The mass distribution, clamp placement, loads and compliance still require review.

## Probe evidence

The final B-rep supplies surface orientation, trims and face identity. The normalized section stack supplies material occupancy using separate CIR profile fields for each outer loop and void. This accommodates the bearing mount section that exceeded the per-node span budget. A top bevel can clip the occupancy only after its plane bounds the whole body, including circular extrema. Probe paths use a signed distance bound on each interval. Subdivision exhaustion refuses access.

The straight stem sweeps along the entry axis, then makes a short normal touch. The stem capsule is enlarged by that stroke. The head is assumed beyond the usable reach plane. The same path can withdraw in reverse. Between-point motion, changing orientation and sampling adequacy are separate problems.

| Trial | Nominal location | Geometric rows reachable | Interpretation |
| --- | ---: | ---: | --- |
| Bearing mount, Ø2 ball, Ø0.8 stem, 40 mm reach | 6/6 | 28/28 | 307 touch references, 175 distinct paths. Nine notes retained for separate review. |
| Vertical probe only | 6/6 | 25/28 | A, thickness and mounting-face flatness blocked. Four dependent controls need datum review. |
| Edited lift of 12 mm and pad 1 moved to (−34, −23) | 6/6 | 28/28 | The edited nest passed an independent recheck of all 175 paths. |
| Edited lift of 1 mm | 6/6 | 25/28 | The nest blocks side entry. |
| First pad under the central bore | 5/6 | 28/28 | Location fails even though access remains. No nest STEP is written. |
| Ø7 ball, MountSize selected | 6/6 | 3/4 | All four Ø6.6 shaft sites fail. The three datum checks pass. |
| Pinned FreeCAD plate with an overlay | 6/6 | 5/5 | The single Ø6 shaft resolves to basic coordinates 22, 27 mm from Q and R. |

The independent plate is the 68 × 40 × 11 mm downward-axis hole control from the STEP trial, with a hole at (−12, 7). The imported position check binds a unique axis from the actual STEP walls to one named target. A separate automated regression exports and reimports a 64 × 36 mm plate with a shaft and counterbore. The mixed countersink specimen remains outside this inspection scope.

## Independent STEP check

Run the [FreeCAD checker](../../../../scripts/qualify-inspection-freecad.py) with FreeCAD's Python after the walkthrough. Supply the part STEP and the complete result folder.

```sh
aetheris build fixtures/Canonical/PMI/showcase-bearing-mount.firmament --output artifacts/local/bearing.step
python scripts/qualify-inspection-freecad.py artifacts/local/bearing.step artifacts/local/inspection
```

FreeCAD 1.0.2 read each nest as one valid solid. Common volume with the part was zero. All six contacts lay on both solids. The checker used OCCT minimum distances from entry, approach and stem segments to the exported solids, plus checks on the contact and ball center. Each distinct path passed.

| Part and probe | Paths | Ball entry vs part | Inflated stem vs part | Ball entry vs nest | Inflated stem vs nest |
| --- | ---: | ---: | ---: | ---: | ---: |
| Bearing mount, Ø2 / Ø0.8 | 175 | 0.080 | 0.250 | 0.500 | 0.750 |
| Same nest, Ø1.5 / Ø0.5 | 175 | 0.300 | 0.200 | 0.750 | 0.950 |
| Imported plate, Ø2 / Ø0.8 | 15 | 0.350 | 0.250 | 0.848 | 1.115 |

All margins are nominal millimetres, before part variation, probe qualification or setup error. The smallest approach clearance was at the left pocket wall near its floor. The small-ball comparison uses `--ball 1.5 --stem 0.5` with the original `--fixture`. Use the comparison to review a stylus choice. Neither trial demonstrates physical measurement capability.

The CLI regression cases cover source edits, a collinear pad set, a missed stop, interference, swapped datum order, conflicting frames, probe limits, missing tolerances and pinned import. A headless Chrome check stepped through all touch references. The reduced-lift review filter showed the three blocked rows and four dependent controls.
