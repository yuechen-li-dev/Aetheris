# Assembly compilation on independent work

December 13, 2026

## Where parallel execution is safe

Two parts can overlap in space and still be safe to build concurrently. The determining question is whether one job can observe another job’s writes.

| Stage | Why the jobs are independent | What stays ordered |
| --- | --- | --- |
| Native spur and internal spur definitions | Each job reads one bound gear, builds a private body, writes its own STEP and collects its own diagnostics. Only local cache misses qualify. | Cache lookup, publication, diagnostics and eviction |
| Occurrence placement | The solver has already assigned world transforms. Instances can share a definition because transforms read its topology and produce private world geometry. | Instance IDs, geometry records and cache keys |
| Solid interference | Prepare each supported convex planar solid once. A row of candidate pairs reads the same prepared data and writes a private list of positive volume proofs. | Results in original pair order |

Template expansion, imports, module resolution, domain callbacks and mate solving remain serial. Gear batching requires at least two eligible definitions and excludes catalogs with inline STEP. The existing kernel scheduler uses a conservative estimate of 50 microseconds per tooth for this batch so the large ring can start alongside the other gears. Other jobs retain first-item sampling. Set `AETHERIS_THREADS=1` for serial execution.

Ordinary template ports now bind against the same offset-preserving catalog as their bodies. Changing a gear literal without shifting later declarations can reuse those ports. The gear interfaces and engagement assertions still run.

## Native measurements

Release, .NET 10, Ryzen 7 7700X. From the Aetheris checkout with HeliosCAD alongside it, run

```powershell
$env:DOTNET_TieredCompilation = '0'
dotnet run --file scripts/measure-planetary-assembly.cs -c Release -- 51 ../HeliosCAD/fixtures/showcase/planetary/stage.firmasm ../HeliosCAD/fixtures/showcase/planetary/carrier.firmament
```

Without file arguments the script uses the smaller canonical engagement fixture. The table measures Helios project compilation from in-memory documents after three warmups, alternating the order of the thread limits. Each round starts a new session. Mesh generation, rendering and disk I/O are outside the timer.

| Median of 51 rounds | One thread | Four-thread limit | Multi-worker gear batches |
| --- | ---: | ---: | ---: |
| Fresh session | 60.23 ms | 57.23 ms | 51/51 |
| Sun bore 14 to 16 mm | 21.44 ms | 19.61 ms | 0/51 |
| Repeat unchanged | 10.36 ms | 9.48 ms | 0/51 |
| Rebuild all three gears | 54.14 ms | 43.40 ms | 51/51 |

The last edit resets the bore and changes backlash from 0.12 to 0.13 mm. Its definition build time fell from 41.99 to 33.14 ms. The single-gear and unchanged cases have no gear parallelism and their small differences varied between runs. All four geometry hashes matched the pre-change run at `342557fb` under both thread limits.

A separate local probe placed 64 copies of the chamfered FixedSpec block from `template-block-pair.firmament` at 24 mm pitch. All 2,016 pairs were disjoint. Replaying pairwise Analyze on the placed bodies took 10.45 ms median versus 0.24 ms for the compiler’s batched interference stage on one thread (31 rounds). Sharing operand preparation accounts for this gain. The whole build took 18.83 ms at one thread and 19.08 ms at four. This small workload gains nothing further from more workers.

## Correctness

The scheduling regressions compare serial and four-thread geometry hashes, STEP text, cache decisions and ordered diagnostics. Rotating the planet teeth out of phase still produces all six gear engagement errors. Domain callbacks stay on their caller. Worker exceptions surface in input order.

The mixed-solid regression exposed an existing false negative. A vertex at (0, 0, 0) was mistaken for a missing point when selecting a volume witness. The witness routine already requires at least four candidates, so it now accepts the origin and lets the scalar triple product reject degeneracy. Both paths find the same four overlaps. Face contact stays valid and curved solids remain outside this convex planar proof.

The affected lane with slow tests passed all 7,438 tests in 20 projects with zero skips. The CLI built the Helios planetary assembly without diagnostics.

## Browser check

Chromium 158 with Telos on NVIDIA Ampere passed the Helios planetary edit sequence, including invalid phase, recovery, depth and include edits. The browser uses one managed thread. Two 11-edit AOT runs in opposite build order gave median bore compilation times of 96.5 and 95.6 ms on the previous runtime versus 70.1 and 75.4 ms with this work. Both builds spent about 18 ms meshing. Browser gains can come from cache reuse and shared preparation only. The AOT timing build predates the separate origin-witness correction. The final non-AOT WASM build passed the same edit sequence.
