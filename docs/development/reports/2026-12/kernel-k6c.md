# K6c · Replay references when a preset changes

A preset preview compiles both versions. The same operation is available through
`FirmamentPresetReplay.Preview` and [the CLI](../../../public/firmament/templates.md#check-what-survives-a-preset-change).
Use `Compare` for two source revisions. An accepted preview returns a text
splice. Neither call writes the source. A failed preview withholds the edit
and `RebindFace` returns no replacement.

## Evidence

| Trial | Measured result |
| --- | --- |
| [Hinge](../../../../fixtures/Regression/Reuse/preset-hinge.firmament), Small → Large | The bracket widened from 40 to 60 mm. All 17 face addresses, 2 part dimensions, 3 CAM selections, 3 mates and 3 contacts survived. |
| Hinge, Small → Loose | Bracket PMI and the shaft operation both followed the bore from Ø10 to Ø12 mm. The pin remained Ø10. The assembly measured 1 mm radial clearance and refused the required 0–0.02 mm diametral interference. |
| Hinge with the same seat replaced by a differently named hole | The new hole reused the face number. Both the dimension and the press contact reported a changed target. |
| [Index plate](../../../../fixtures/Regression/Reuse/preset-index-plate.firmament), Three → Five | The pilot moved from definition face 10 to 12. A new pattern member took face 10. The face pick, PMI and shaft operation all followed the pilot. |
| Index plate, Five → Three | Both removed hole walls and both removed shaft operations were reported missing. No edit was returned. |
| Additional two-plate stack with a shared selection | The fixed mate at the lower plate's published top frame moved the upper plate from Z = 12 to Z = 18 mm. Each occurrence retained its own seven face references and bore dimension. |

To repeat the CLI trials, copy the index plate under `artifacts/local` and
change `Sizes[Five]` to `Sizes[Three]` for the growing pattern. Select owner
`IndexPlate/Selected`, field `Spec`, CAM scope `part`. For the hinge select
`Selected`, field `Spec`, CAM scope `Hinge.Bracket`. Use
`fixtures/Canonical/CNC/shop.firmament` for both.

The CLI checks applied returned edits to copies. Both index plates reimported
as one enclosed manifold with four and six cylinders respectively. Following
`GEOMETRIC_ITEM_SPECIFIC_USAGE` to `ADVANCED_FACE` and its carrier in the STEP
files found the Ø8 mm pilot on #219 and #275. The wider hinge AP242 export
contained three occurrences. The pin diameter and seat size led to distinct
Ø10 mm cylinders. Reinspecting its source gave zero gap at the seat and
press contact and 0.2 mm at the journal.

## Boundaries

The construction source, role, selector and occurrence distinguish targets.
Face numbers are evidence within one definition. Assembly contacts cross the
STEP mapping within each build to reach the same construction addresses.
Ambiguous targets or incomplete face coverage block automatic application.
A preset change can move an indexed pattern member while preserving its name.
Review new coordinates and regenerate paths.

Machining replay binds a fresh automatic setup for a single requested part
with the supplied shop library. It checks operation identities, coverage
and shaft-wall targets. This does not certify stock, collision clearance,
fixture reuse or machine commands. The report covers ordinary template
parts, face-associated part PMI, mates and contacts. Other geometry producers,
external catalogs and edge-only dimensions require additional evidence.

## Qualification

The Release `affected --base 50d0514a --include-slow --with-suite Cnc` lane
passed 8,891 tests across 23 projects, including five replay cases. Release
category and opt-in sculpting tests were excluded. Five focused public
documentation checks also passed after the guide update.
