# CAM M6 · LinuxCNC post and independent replay

**Software gate passed for both locked +Z jobs.** The [CLI guide](../../../public/firmament/cnc.md#check-a-linuxcnc-program) covers reproduction, the accepted subset and the setup assumptions.

`build --post linuxcnc` requires the dependency lock and the complete [process plan](cam-planning-m5.md). The emitter writes the work-coordinate events to a staged file. A separate reader sees only the program bytes. It reconstructs the modal state, slot, compensated return, spindle, coolant, linear moves and signed XY arcs. The checker compares these with the plan in order and attaches feature and stage IDs for structural replay and a fresh sweep against the compiled STEP. It publishes the package only after that check. `validate --replay-nc` checks an existing file without emitting another program.

| Locked fixture | Lines | Events | G2 / G3 | Passes | Stock columns | Decoded removal (mm³) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Plate | 193 | 180 | 0 / 0 | 3 | 153,600 | 2,122.16 |
| Profiled mount | 2,278 | 2,235 | 258 / 112 | 22 | 1,400,000 | 284,788.74 |

Each decoded stock result matched the entire original verification object, including bounds and all pass volumes. The two plans matched the saved M5 jobs after excluding the controller receipt and change to `canPost`. Separate validation reproduced both receipts. Two builds of each package matched byte for byte across all eight files, including the source snapshots and lock.

| Program | SHA-256 |
| --- | --- |
| Plate | `708cbc6130b6184bbbb37ee51940aedfb0b25a6f653cded420542a84a100cee6` |
| Mount | `380ca9d68450d4467be7eac0119f003e24eca511fc6096114912a93f733f6ad4` |

## Negative checks

Reversing the first mount arc failed CLI validation at line 121, event 112, Island/hub roughing. Tests also rejected a shifted center, changed work frame or H offset, wrong tool, missing seat, altered motion, feeds, RPM, coolant, units, extra commands, stale dependencies and missing locks. Equivalent decimal spelling and CRLF line endings passed with a new byte hash. Existing packages survived attempted replacement.

The seven CNC classes passed 101 tests. The overlapping scoped fast lane passed 4,218 tests across CLI, FrictionLab and Firmament (Language, Profile, Pmi, EdgeFinish, Assembly and Holes). Chrome checked both review pages, playback, controller status, inspection notes and narrow layout. The affected, slow corpus and full release lanes were outside this run.

## Boundary

The [external LinuxCNC check](cam-linuxcnc.md) subsequently ran both programs through the standalone interpreter. No physical controller or machine was run. The reader is independent of the emitter and reuses the kernel's stock verifier. Tool-change return blocks must restore the planned compensated clearance pose. External G54 and tool table values, initial positioning and the controller's tool-change travel are assumptions. The shop data is synthetic. The 21 µm bearing bore tolerance, Ra 0.8 finish, workholding and process capability require separate evidence. Multi-setup transfer, AP238 and the Helios CAM workspace remain open.
