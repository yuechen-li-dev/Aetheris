# CAM M4.5 · Shared Firmament authoring

The [shop](../../../../fixtures/Canonical/CNC/shop.firmament) uses records for stock, cutter and pass data. It derives EM4 from EM6, specializes a roughing pass and checks engagement at specialization. The [mount](../../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) derives its perimeter settings from the imported finishing defaults. The [plate](../../../../fixtures/Canonical/CNC/plate-cycle.firmament) selects its own blank and seat cutter.

## Compiler boundary

The module graph still owns includes and dependency locks. FirmamentDomainBinding owns the projected syntax, data, template expansion, nominal values and common requirements. The shared Concept checker verifies the exact pass contract, including inherited members. Unrelated typed construction values go through ordinary claim validation. CNC supplies mounted-object lookup to the shared numeric evaluator. That lookup follows named links, memoizes field values and rejects dependency cycles.

The job still selects one target and one blank. Existing direct stock and cutter Concept Structs remain supported. Require can use compile-time values such as EM6.diameter. Mounted relationships such as tool.cutter.length resolve in CNC expressions after specialization. The two supported cycles, support and setup remain domain-owned. This change adds no machine commands or stock transfers.

## Comparison with the saved M4 builds

Each row compares the entire job.json from before the migration, after the migration and after locking a copy of the new sources. All three files for each job matched byte for byte. The fingerprint includes the tool inventory, ordered events, support geometry, verification bounds, pass volumes and findings.

| Job | Events | Passes | Verification | SHA-256 of job.json |
| --- | ---: | ---: | --- | --- |
| Plate | 180 | 3 | Verified | `2217056c6e11f6d394eccf038c10b1477e5f5a36242e4f5a6f91550d5a21e21c` |
| Mount | 2,235 | 22 | Verified | `59061677d186f9b2b60ca298c7f8f889486ffb68768698942893c4024afc8329` |

Run the [M4 commands](cam-stock-m4.md) to regenerate both reviews. The incomplete mount still exits 1 with `cnc-incomplete` under strict verification. Chrome replay passed on the two complete jobs and the incomplete example at 1420 and 390 px.

The [guide's LightBulk example](../../../public/firmament/cnc.md#derive-a-milling-pass) produced 1.2 mm step-over on EM6 and 0.8 mm on EM4. Both plate builds verified. The plate uses its finishing tool for facing, so this exercise checks policy binding. The mount exercises actual roughing paths.

## Regression coverage

The scoped Release fast lane passed 4,197 tests across CLI, FrictionLab and the Firmament Assembly, EdgeFinish, Holes, Language, Pmi and Profile suites. This includes 12 CNC language cases and the nine M4 verification cases. Slow and corpus suites were excluded. Rebuilding the previous plate and shop source with the new compiler reproduced the same job JSON.
