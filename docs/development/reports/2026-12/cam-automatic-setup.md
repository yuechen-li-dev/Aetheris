# Automatic milling setup check

The [generator](../../../../Aetheris.Kernel.Firmament/Cnc/CncSetupProposal.cs) receives the active Mechanical source. It reads the bottom section, removal bands and named obligations. It emits a regular CNC job for the shared review shop. The [regression](../../../../Aetheris.CLI.Tests/CncAutomaticSetupTests.cs) starts with just the model and shop, writes the proposal, locks the three files, then runs the CLI build and LinuxCNC post.

| Model | Operations | Exit reliefs | Mounted tools | Tool selections | Feed minutes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Plain base | 2 | 0 | 1 | 1 | 2.51 |
| Plate | 3 | 1 | 2 | 3 | 3.42 |
| CheckedPlate | 3 | 1 | 2 | 3 | 2.02 |
| CounterboredPlate | 4 | 1 | 3 | 4 | 2.74 |
| OffsetTray | 6 | 2 | 5 | 6 | 7.17 |
| MachinedBlock | 10 | 3 | 6 | 11 | 35.37 |
| BearingMount | 15 | 5 | 7 | 12 | 132.64 |

All seven jobs passed stock verification against the final STEP and controller replay. The [offline checker](../../../../scripts/qualify-cnc-linuxcnc.py) ran the posted programs through LinuxCNC rs274. The largest difference in printed coordinates was 0.00004999 mm. The largest absolute difference in programmed feed time was 0.001211 s or less. These measure trace agreement. They say nothing about physical accuracy, rapid travel, workholding strength or total cycle time.

The [tray](../../../../fixtures/Canonical/CNC/offset-tray.firmament) exercises mixed drills, an offset R3 pocket and nonzero bottom Z. Increasing span from 64 to 80 mm moves its right exit from X22 to X30. The test also puts the exit too close to the side, tightens the pocket to R2 and removes or duplicates the matching drill on the counterbored plate. Each blocks generation or completion at the relevant stage.

The generated BearingMount uses nominal diameters. The [authored job](../../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) supplies additional process and inspection decisions. A nominal drill and a verified motion trace provide no evidence of bore capability. Keep the authored job for that review.
