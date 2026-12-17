# Machined block CAM check

The [job](../../../../fixtures/Canonical/CNC/machined-block.firmament) exercises a rectangular pad, rounded pocket, through drill, counterbore, countersink and outside chamfer. Helios supplies its current editable model to a flat copy of the same job. The [CNC guide](../../../public/firmament/cnc.md) describes the supported shapes and tool choices.

## Material and reach

The pocket keeps its 20 × 16 × 4 mm envelope. With R4 corners the removed volume is 4 × (320 − (4 − π) × 16) = 1,225.06 mm³. The 14 mm square pad has sharp external corners. The profile cutter center follows a circular arc at each outside corner. Stock simulation uses a rectangular protected area and tests the entire connecting segment against that area.

The Ø6 shaft and the Ø12, 90° countersink share an axis. The cone adds 36π mm³ to the drilled core. Its small end lies 3 mm below the face. The Ø2 tip of the Ø14 taper tool reaches 5 mm below the face to form that cone. The motion validator recomputes the tip depth from the mouth. The stock verifier samples the reimported STEP conical surface. The core precedes the seat even after pass grouping.

## Replays

| Case | Planned | Tool selections | Straight feeds | Arcs | Programmed feed minutes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Helios default source and original passes | 10/10 | 11 | 729 | 60 | 35.3711 |
| Same block, compare tools and group passes | 10/10 | 9 | 445 | 64 | 17.9992 |
| Changed pad 16 × 10 × 5 mm, R5 pocket, compare tools and group passes | 10/10 | 9 | 432 | 64 | 18.3764 |

The first two rows isolate the combined policy change. Both alternative runs selected WideRough and WideFloor. Feed time excludes rapids, tool changes and setup. All three posted programs reached PROGRAM_END in the standalone LinuxCNC 2.9.4 interpreter using the [offline checker](../../../../scripts/qualify-cnc-linuxcnc.py). Its maximum printed coordinate difference was below 0.00005 mm. The sparse magazine exposed a previous assumption in the checker. SELECT_TOOL identifies T7 while CHANGE_TOOL uses the fifth entry of the synthetic table ordered T1, T2, T3, T6, T7, T8. The checker validates both and the synthetic length offset. The original plate and mount packages also replayed. Changing the first tool number, table index or offset in separate trace copies caused three independent refusals.

In the default browser run the downloaded ZIP contained the active project inputs and a controller hash matching the program. The final 780 × 520 WebGPU heightfield agreed with CPU replay at 0.001 mm. The original sharp pocket failed posting with a diagnostic for the recess and no program file. Radius smaller than roughing needs, a mismatched taper angle and an undersized taper also block coverage.

The comparison covers software behavior and sampled stock. Workholding, actual machine limits, tool qualification, inspection and physical parts remain outside the test.

