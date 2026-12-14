# CNC M1 · Bearing mount job

`schema CNC` now has a file compiler and CLI validate/build route. The shared module graph resolves the typed Part and shop includes. The shared expression evaluator binds dimensions and the structural Concept checker checks the policy's members. The M0 section calculation moved to the kernel so the lab and job use the same geometry.

Reproduce with the [CNC guide](../../../public/firmament/cnc.md). The example's rectangular blank and tool inventory are illustrative. The compiler carries the material label without asserting cutting data.

- A 140 × 100 × 32 mm blank produced five bands and 23 removal regions. The STEP residual remains 218.666667 mm³ from the perimeter chamfer. The 6.6 mm drill matches four shafts by diameter. The bearing bore has no matching drill.
- Increasing blank height by 3 mm added 42,000 mm³ to the removal volume and shifted the bottom work Z from −32 to −35 mm.
- Changing the roughing assembly from EM6 to EM4 recomputed step-down and step-over from 3 and 1.8 mm to 2 and 1.2 mm without changing the policy.
- Selecting an alternative work origin of (−65, −45, 0) moved mountA to work XY (12, 12), with entry Z 14 and end Z 0. The browser review matched the compiler. Setup changes do not simulate intermediate stock.
- A changed shop dependency failed a locked build. A second product, BossPocketMountingBlock, retained its own hole and pocket with no STEP volume difference.

Release builds and the scoped fast lane passed. The CLI ran 718 tests, FrictionLab 30 and Firmament Language and Profile 2,071. The full release lane was not run. The browser check exercised setup switching, feature selection, reset and a 390 px viewport.

This is a setup review. Maximum increments and allowances are validated policy inputs. The compiler has yet to compute cutter-center offsets, entry and linking moves, workholding clearance or machine programs.
