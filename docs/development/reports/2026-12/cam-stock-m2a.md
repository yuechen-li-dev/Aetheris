# Level stock, entry and linking on the bearing mount

Build the [job](../../../../fixtures/Canonical/CNC/bearing-mount.firmament) with the [CNC guide](../../../public/firmament/cnc.md). For the alternate run set only Bulk.floorAllowance to 0mm in a copy of the shop library. That gives the rougher responsibility for the final floor surface.

## Hub measurements

| Variant | Cutting chains (m) | All travel (m) | Retracts |
| --- | ---: | ---: | ---: |
| Original raster, 0.1 mm floor | 68.330 | unplanned | unplanned |
| Trimmed raster, clearance between all strips | 64.186 | 69.661 | 36 |
| Trimmed raster, checked direct links | 64.186 | 67.214 | 19 |
| Direct links, zero floor allowance | 34.936 | 37.697 | 17 |

The unchanged job saves 6.1% of XY chain length by accounting for cutter overhang at the rectangle edges and corners. Pairing each tangent row with an adjacent split strip removes 17 retracts. Travel includes entry, linking and retracts. Chain length excludes those moves even when feeding. Neither metric estimates cycle time.

## Where CIR helped

Use the CIR profile extrusion and subtraction backend for the material still owed by a feature. Compact each checked raster into a nominal cleared section and retain the wall and floor levels. A residual core must be absent for a contour-only finish. Recheck the rough strokes on the finishing grid and require both prior disk coverage and CIR absence before crediting each prior point. The ordinary job retains its full floor raster. Even 0.001 mm of floor stock retained it on all three features. With zero allowance the hub still had 55.54 mm³ at its wall before the final contour. Of 311,976 floor probes, 311,296 were already clear and 680 needed the final pass. The shifted work origin and Ø5 / Ø3 variant also passed.

## Evidence and limits

Both jobs planned all three features and had zero misses across 684,848 rough and floor sample points each. An independent JSON replay checked continuous XYZ endpoints, clearance height, link clearance samples and reconstructed travel lengths. Chrome playback, stage and level selection, contact zoom, entry Z readout and the 390 px layout worked for both.

Use this for +Z feature review. The model assumes an exposed top, free space outside the stock, ramp-capable cutters and unobstructed setup clearance. It tracks nominal per-feature material at level boundaries. It cannot establish continuous sweep coverage, cross-feature stock evolution, surface quality or fixture and machine safety.

Release builds and the scoped fast lane passed with 724 CLI, 30 FrictionLab and 2,071 Firmament Language/Profile tests. Slow and full release lanes were excluded.
