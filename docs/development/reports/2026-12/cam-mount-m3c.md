# CAM bearing mount coverage and replay

2026-12-14 · [Profiled job](../../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) · [Part](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament) · [Guide](../../../public/firmament/cnc.md)

**Verdict.** The profiled job passes strict coverage and structural replay with 15 operations, 22 passes and 2,235 events. The original 140 × 100 × 32 blank and Mechanical part are unchanged. The [partial job](../../../../fixtures/Canonical/CNC/bearing-mount.firmament) still fails strict coverage with 12 missing operations and three blocked paths. The [small plate](../../../../fixtures/Canonical/CNC/plate-cycle.firmament) still passes.

## One setup

The process assumes adhesive retention on a raised 120 × 80 × 16 mm rectangular pad, inset 5 mm from the finished edges. Five independently located reliefs provide through clearance. The model checks the retained footprint, relief separation, radial and axial clearance, cutter reach and holder height. The interior cuts precede outside profiling. The cutter removes the complete trim strip and the part stays on the pad for the chamfer. The job needs no transfer. The compiler rejects multi-setup bonded jobs until it can carry stock and support state across setups.

| Work | Review evidence |
| --- | --- |
| Face, island and pockets | Work Z −4, −18 and −24 mm |
| Center bore | Ø21.5 rough drill, 0.25 mm radial stock, nominal Ø22 finish envelope |
| Four fasteners | Ø6.6 through, Ø11 seats ending at Z −24.5 mm |
| Outline | Five levels to Z −32.3, 6 mm centerline offset, four tangent quarter arcs |
| Chamfer | Top outer receipt, 1 mm break at 45°, 218.666667 mm³ |

## Verification

The scoped Release fast lane passed 3,352 tests across CLI, FrictionLab, and Firmament Language, Profile, Pmi and EdgeFinish. Slow and corpus tests were excluded.

Locked and normal builds emitted byte-identical job JSON. Independently reconstructing nominal dimensions from the exported contours, tool envelopes and axial moves gave 284,787.357488 mm³ of removal. This matched the blank minus reimported STEP volume to within 0.000001 mm³. The calculation assumes complete clearing inside the inferred boundaries.

Tests cover shifted work coordinates, absent and displaced support, narrow and shallow exits, tool mismatches, flute reach, holder clearance, inadequate taper and a corrupted arc. Chrome exercised pass selection, support overlay, playback, inspection notes and a 390 px viewport.

The bore's +0.021/−0 mm tolerance, Ra 0.8 finish and other PMI still require inspection. Bond strength, fixture loads, machine travel and local stock evolution remain unverified. Posting stays disabled. Next is M4 replay against an evolving blank.
