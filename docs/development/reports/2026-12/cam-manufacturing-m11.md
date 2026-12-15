# Manufacturing assertions and feature time

The [bearing mount job](../../../../fixtures/Canonical/CNC/bearing-mount-production.firmament) can meet a 90-minute programmed feed budget, ten tool selections and a 70° first-depth island contact limit. Use the [manufacturing checks](../../../public/firmament/cnc.md#assert-manufacturing-requirements) with both island options, pass scheduling and adaptive clearing. The part stays unchanged.

| Job | Feed minutes | Loads | Sampled peak | Outcome |
| --- | ---: | ---: | ---: | --- |
| Original | 141.50 | 13 | 180° | Three limits exceeded |
| Wide tools and grouped passes | 70.42 | 10 | 180° | Contact exceeds 70° |
| Adaptive with the same tools and order | 77.75 | 10 | 68° | All six checks proven including controller replay |
| Adaptive requiring inspection assignments | 77.75 | 10 | 68° | Unknown inspection evidence blocks publication |

The standard and grouped jobs spend 112.79 and 41.72 feed minutes on the hub respectively. All 71.07 minutes saved are attributable to hub passes. Original floor clearing alone consumes 62.31 minutes. Shared facing stays separate. Savings refer to the comparison baseline within each strategy, so compare absolute times when changing strategies.

## Interpretation

- The assertion imposes a requirement. A selected verdict holds evidence or a counterexample. Unknown holds neither. Missing data cannot qualify a required check. The pre-post check defers controller replay until bytes exist.
- The contact result uses the compiler's one-degree rays. The finer external study measured 68.75° for the same path. Neither establishes a continuous or whole-job bound.
- The generated adaptive program matched the existing adaptive control byte for byte, SHA-256 `dbb9829476e5a2a4f189ba17a9a7ffb7b1fc1a36228d8c9fab39c1af4a820e6d`. The assertion does not participate in candidate ranking.
- The partial mount disproved coverage and yielded unknown time and tool counts. The complete plate proved the checks, and a corrupted controller program disproved replay. No inspection method assignment or physical capability is established.

## Qualification

Run `python scripts/test-lane.py affected --jobs 2` and `dotnet test Aetheris.CLI.Tests -c Release --no-build --filter FullyQualifiedName~Cnc`. The affected lane passed 5,549 tests across 13 projects. The CNC filter passed 88 including the slow bearing-mount cases. Counts overlap.

Chrome opened three offline reviews and expanded hub passes. The Release WebAssembly runtime built the counterbored plate in memory. A ten-selection limit returned a program and receipt. Lowering the limit to one withheld both and identified the first excess load. These are software checks with synthetic shop data.
