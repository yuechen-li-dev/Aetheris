# Firmament spelling normalization performance

Part and sheet metal builds now reuse the normalized spelling of identical input text through the end of the synchronous compilation. Nested builds on the same thread share the lookup. The outer build releases its entries on return or exception. The schema generator derives canonical and preferred field spellings from the existing construct declarations. Domain-owned spelling rules continue to supply additional fields. Linking words use direct ordinal matching.

## NativeAOT measurements

The control was a clean rebuild of Aetheris `a6e0baaf9781`. The candidate used the same source with these compiler changes. Both used the BREPBench runner and fixtures at `6818143431ba`, the same Linux x64 Release publish command, and exact STEP output. Each observation launched a fresh process on one Ryzen 7 7700X logical CPU under WSL, with inputs and outputs on Linux tmpfs. Case and binary order were randomized within rounds. Build times use the runner clock between its two harness pauses. Empty startup measures whole-process wall time separately.

| Case | Control median | Candidate median | Paired median saving |
| --- | ---: | ---: | ---: |
| CTC-01 | 210.47 ms | 191.95 ms | 16.80 ms |
| CTC-03 | 106.36 ms | 99.03 ms | 7.58 ms |
| CTC-05 | 404.36 ms | 388.69 ms | 16.88 ms |
| Box | 4.72 ms | 4.60 ms | 0.16 ms |
| Cylinder | 6.87 ms | 6.86 ms | −0.03 ms |
| Empty startup | 16.97 ms | 16.60 ms | 0.37 ms |

The focused run used 15 paired repetitions per CTC part and 31 per primitive or empty launch. The binary grew by 44,832 bytes. Startup remains dominated by NativeAOT image initialization.

Across all 207 STEP-producing cases, seven paired rounds gave a 3.65% reduction in build time by case-weighted geometric mean of the per-case median ratios. The median case moved from 6.19 to 6.01 ms, the 90th percentile from 16.49 to 15.94 ms and the sum of per-case medians from 3.262 to 3.164 s. Of the 207 cases, 182 recorded a lower paired median time.

## Geometry parity

All 207 STEP files matched the original runner byte-for-byte. All 26 refusals retained their exit codes and replies. The benchmark's exact STEP grader passed CTC-01, CTC-03, CTC-05, box, cylinder, sphere and box-minus-through-cylinder. Aetheris CLI reimported CTC-05 as one body with one shell and 305 faces.

The Release solution build succeeded. The full serial test lane completed across 20 projects with 7,280 tests passed and two skipped.
