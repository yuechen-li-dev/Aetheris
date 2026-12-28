# M21 · Cutting both soft jaws in place

[Run the mounted workflow](../../../public/firmament/cnc.md#machine-a-mounted-pair) with the example shop's Production profile and ReviewMount. The two reviews used the Helios rounded plate and a local McMaster 6283K72 pawl STEP. The supplier file stays outside the repository.

| Case | Loaded spacer width | Motion events | Programmed feed time | Stop |
| --- | ---: | ---: | ---: | --- |
| Rounded plate | 38 mm | 515 | 15.461 min | None |
| Pawl | 6 mm | 381 | 6.770 min | Ø3 mm pin in an 8 mm deep socket |

## What changed

The mounted setup keeps one tool and one work offset. A half turn about Z places the moving cut without reversing arcs. Rows that extend into the opening are clipped outside stock so the end mill has room to approach the second jaw. Each side treats the opposite blank as uncut. A narrow-gap trial still hit the moving blank on event 4 and was refused.

The example declares 0.005 mm take-up at 1000 N. The free spacer is that much wider than the loaded opening between the blank fronts. Each blank has two recessed M4 × 22 fasteners with 8.5 mm nominal engagement. After machining, releasing the moving carrier by 0.505 mm allows spacer removal. The pawl stop rail has two Ø2 register pins and two underside M3 × 16 screws. The rail is absent during jaw machining.

## Evidence

- The compiler reopened both prepared and finished STEP solids and compared their height differences against the shoulder removal on 160,000 columns per jaw. The posted program was decoded and replayed against both stock targets. Checks cover travel, transfer height and swept cutter, shank and holder clearance. A modified 4.25 mm depth in place of 4 mm failed readback.
- [FreeCAD check](../../../../scripts/qualify-mounted-freecad.py) with FreeCAD 1.0 independently reopened each solid, checked contacts and tested pairwise common volumes at discrete setup and changeover positions. The loaded spacer touched 704 mm² of each jaw after cutting. The rail cleared the pawl by 0.5 mm and the stop pin touched it. All three assembly STEP exports reopened for both jobs.
- [LinuxCNC check](../../../../scripts/qualify-cnc-linuxcnc.py) ran both programs through rs274. Each used one tool selection and one spindle start. The maximum coordinate difference in the printed traces was under 0.00005 mm. Feed time differed by less than 0.00036 seconds. These are interpreter comparisons. Programmed feed time excludes rapids and setup overhead.
- Release build succeeded. The affected test lane including slow tests passed 8,615 tests in 23 projects. The CLI suite passed 980 tests again after the final setup sheet and help edits.

## Limits

The example assumes prepared receivers, pre-counterbored blanks, compatible vise slides and access beneath the bed. Nominal thread envelopes do not define tap drills or fits. The calibration is illustrative. There is no clamp elasticity or fastener strength calculation, physical cut, or continuous proof of manual insertion. Stock checks are sampled. The next step is to register actual transferred stock and verify workpiece cuts in these jaws.
