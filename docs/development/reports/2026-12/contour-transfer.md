# M22 · Register OP10 stock in contour jaws

[CLI workflow](../../../public/firmament/cnc.md#transfer-a-profiled-part-into-the-mounted-jaws) · [Jaw preparation](mounted-jaws.md)

The rounded plate starts as an 88 × 58 × 15 mm billet. OP10 faces and profiles it on a bonded pad. The McMaster 6283K72 has a sharp concave hook. The review explicitly requires its outside profile to be supplied at 9 mm thickness without a pivot bore. OP10 faces it and drills the Ø5 pivot through a relieved backing. Both use the example shop's material and cutting recipes for software review. Supplier data stays outside the repository.

## Registration and replay

The supplier underside faces up in OP10. The transfer uses the actual cutter sweeps, including drill tip and breakthrough. The intermediate STEP is an independent height target for those sweeps. Each column must be empty or faced at the seating datum. The transfer receipt records empty runs in OP10 row order, including air outside the profile. At X180, row j becomes row ny − 1 − j. Each OP10 height becomes that column's lower stop in OP20. This preserves the pivot opening and avoids cutting air twice in the material balance.

The registration checks both installed shoulder profiles with CIR, counts supported interior cells, checks the pin and rejects overlapping stock. OP20 uses the installed fixture with the spacer removed. The collision envelopes include both jaws, the hardware and carriers and, where needed, the locator and rail. OP20 faces the exposed 1 mm. The simulation checks the final thickness, datum, volume bounds, motion and fixture clearance on both planned and decoded paths.

| Measurement | Rounded plate | Pawl |
| --- | ---: | ---: |
| Grid cells at 0.1 mm | 510,400 | 110,400 |
| OP10 / OP20 events | 95 / 27 | 22 / 15 |
| OP10 remaining, sampled / FreeCAD (mm³) | 51,821.12 / 51,821.451 | 2,549.26 / 2,549.434 |
| OP20 removal, sampled / FreeCAD (mm³) | 3,986.24 / 3,986.265 | 364.18 / 364.205 |
| Fixed / moving seat area in FreeCAD (mm²) | 473.13 / 473.13 | 175.50 / 54.94 |
| OP10 / OP20 programmed feed time (min) | 4.410 / 1.672 | 0.603 / 0.483 |

## Independent checks

[FreeCAD](../../../../scripts/qualify-mounted-freecad.py) with `--turn <package>/turn` reopened AfterFront.step, physically rotated it in the assembly frame, checked insertion at discrete heights and checked the seated solid against the installed components. It found no common volume with the fixture. The pawl met the pin and cleared the rail. Clipping at the back datum independently left zero missing volume against either supplier solid. The plate had zero excess. The pawl retained 1.740 mm³ at the uncut edge breaks. The job and setup sheet report this outstanding operation.

[LinuxCNC](../../../../scripts/qualify-cnc-linuxcnc.py) interpreted the two programs in each turn folder. The largest printed coordinate difference was below 0.00005 mm. This checks execution semantics, not physical accuracy.

A 0.25 mm shift into the fixed jaw originally reached an odd scanline crossing count before the collision check. Shared STEP endpoints now prevent an arc and line disagreeing at a scan row due to trigonometric rounding. The shifted stock reaches the intended collision refusal. Other controls include an obstructing carrier, wrong drill, mirrored bore and deepened back cut.

## Qualification

The Release build succeeded. The final `affected --include-slow --jobs 2` lane ran 23 projects with 8,615 passes, zero failures and two optional drawing rasterization skips (external pdftoppm). All 982 CLI tests passed.

Two earlier three-worker runs reported isolated CLI failures in the mounted-pair test and billet test respectively, in addition to the now-corrected scanline issue. The failing billet package replayed unchanged. Four consecutive focused runs under load passed all three mounted and transfer cases. The intermittent failures have no confirmed cause. The supplied hook requested as a billet now refuses with guidance to use a preform.

## Scope

This verifies a bounded two-sided process in software. The exact supplier edge finishes, producing the hook preform, adhesive suitability, material selection, force, deflection and physical setup verification remain separate. The review supports one constant profile with circular through bores and planar back facing. It does not infer arbitrary OP20 features from a STEP or measure real stock.
