# Contour jaws and blank machining

The rounded plate is located by the two jaws alone. The pawl needs a separate stop. Both cases produced editable Firmament jaw models, STEP solids and verified software-review programs for **individually held** blanks. The CLI instructions are in [CNC](../../../public/firmament/cnc.md#match-jaws-to-a-profiled-part).

## Grip experiment

Used the 80 × 50 × 12 mm R4 plate in HeliosCAD (`fixtures/cam/Profile.step`) and a local McMaster 6283K72 pawl. The supplier file stays outside git. Both runs used the Production shop, 80 × 20 × 18 mm blanks, 4 mm grip and a 4 mm finish mill. The backing openings were 78 and 46 mm. The pivot hole reduced the pawl seats from 6 to 5 mm.

| Part / jaw | Planned side contact mm² | OCCT side mm² | OCCT seat mm² | Overlap after 0.02 mm inward shift mm³ |
| --- | ---: | ---: | ---: | ---: |
| Plate fixed | 313.133 | 313.133 | 473.133 | 6.237 |
| Plate moving | 313.133 | 313.133 | 473.133 | 6.237 |
| Pawl fixed | 137.029 | 137.029 | 168.307 | 2.710 |
| Pawl moving | 31.536 | 31.678 | 53.201 | 0.631 |

The contact estimate counts only the shared constant-height band. The supplier's edge breaks end at different heights. FreeCAD 1.0 read each exported jaw as a valid single solid. All four touched with zero common volume. The jaw pairs cleared each other by 38 and 6 mm. Lifting the parts by 0.01, 0.25, 1 and 3.99 mm produced no interference. These are discrete insertion checks.

FreeCAD rotated the pawl about its pivot (11, 0). At −0.1° it hit the fixed jaw. At +0.1° both jaws cleared it. The first-order contact test caught this unilateral escape. With `--stop-diameter 3` the planner placed the exposed pin tangent to a straight flank. The +0.1° control then hit the pin by 0.07923 mm³. The pin clears the closest jaw by 1.148 mm. An 8 mm pin was refused. Run [the independent check](../../../../scripts/qualify-jaws-freecad.py) with FreeCAD Python and `--pivot 11 0` on the pawl or `--pivot 0 0` on the plate.

## What the geometry stack handled

* The section reader needed finite cone trims, complementary semicircle identity and a winding fix for complete cylindrical bores. The pawl section retains the concave flank and pivot bore. Spline trims confined to the edge breaks do not become jaw walls.
* Finite line and arc support functions set the maximum exposed arc and tangent runout. CIR evaluated installed wall distances at intervals up to 0.1 mm on the outer section, with 1,646 checks on the plate and 787 on the pawl including the pin. Hole clearance uses analytic extents. Sampling alone cannot establish restraint. The separate contact test requires the frictionless planar normals and their moments to positively span three dimensions.
* Concept Struct guides trace the retained wall. Compose builds a backing and raised land directly. No freeform subtraction, triangle offsets or external geometry engine in generation. CAM consumes that same model. General open shoulders need more planning. This path accepts a single tangent, concave, X-monotone shoulder open to −Y, with outside entry, one mill and zero allowances.

## Machining experiment

| Part / jaw | Controller events | Programmed feed min | STEP removal mm³ | Swept bounds mm³ |
| --- | ---: | ---: | ---: | ---: |
| Plate, each | 259 | 8.196 | 1,895.285 | 1,863.76–1,926.88 |
| Pawl fixed | 211 | 4.273 | 730.939 | 715.40–747.84 |
| Pawl moving | 185 | 3.704 | 331.891 | 323.16–341.40 |

All four stock replays passed at 0.1 mm pitch (160,000 columns per blank). The moving pawl jaw first returned inconclusive near X 10.05, Y −9.95. The shallow runout crosses the first row below its center. Where the interval test lacks a neighboring row, the verifier now reads the STEP again 1/16 pitch inside the edge, within the same three columns. Center gouge and residual tests, the 0.212132 mm XY bound and the volume test are unchanged.

[LinuxCNC rs274](../../../../scripts/qualify-cnc-linuxcnc.py) replayed the four posted packages offline. The largest printed coordinate discrepancy was 0.00004661 mm. Feed time differed by less than 0.000196 seconds. The times exclude rapids and machine overhead.

Two negative controls checked revision handling. A 0.1 mm backing-height edit on the offset plate invalidated the generated job lock. Replaying a copy of the pawl moving-jaw program with cuts deepened from 4 to 4.25 mm was refused at event 96. The original 185-event program passed.

## Boundary

This establishes nominal fit and software motion agreement for these examples. The generated pin needs a mount. No fastener pattern, force, friction, preload, distortion or physical cutting trial is qualified. The review vise grips each pre-sized blank separately. Cutting a mounted pair against a spacer requires a different fixture and shared stock model. Recheck fit after edits. The jobs do not establish that the incoming workpiece can itself be machined in these jaws.
