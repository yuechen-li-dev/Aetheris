# Bench cold start: where the milliseconds went

brep-bench starts the native runner once per case, so a cold process is what the bench times. On the
2026-12-19 board, Aetheris's median pass took 14.8 ms, of which 3.1 ms was start-up. The Rust kernels' medians
were 2–7 ms, with about 1 ms of start-up. This report profiles a cold run with callgrind (instruction counts) and
wall time in the 2-core container, which is about 7× slower than the bench host.

## Where a cold box went (116M instructions, shipped runner)

| Part | Instructions | Cause |
|---|---|---|
| Rehydrating dehydrated data | 68M | NativeAOT's default on Linux: frozen data is compressed and rebuilt at every start |
| Static bases | 18M | 14,695 types with static fields, each a pinned allocation on the slow path |
| Relocations | (wall time, not instructions) | a PIE with 1,084,231 relative relocations (26 MB) applied at every start |
| Main | 29M | of which: display CIR for Helios 8M (SHA-256 of the STEP text loads OpenSSL, 7.4M), regex construction about 8M, the rest compile |

Parsing the case's Firmament source is 20–40 µs once warm. When cold, its cost is the regexes it builds, not the parse.

## Changes

Aetheris (all four bench sources produce byte-identical STEP):

- `FirmamentStepExportResult.Cir` is built on first read (`CirReport`). A measurement or an export never reads it.
  Building it lowers a display shader and hashes the STEP text, and the hash is what loads OpenSSL.
- `NativeGeometryCirMirrorSummary.EstimatedVolume` is sampled on first read. A dense estimate always succeeds and its
  bounds are the field's own, so the mirror's status does not change. Only tests read the volume. It was 27% of a
  cold primitive cylinder, and the warm compile went from 8.4 ms to 1.4 ms.
- The 105 `static readonly Regex` fields in Firmament are `[GeneratedRegex]` (one `*.Patterns.cs` beside each file),
  so a cold process no longer parses them. The static `Regex.Match(input, pattern)` calls (about 419) still
  parse on first use. A bigger `Regex.CacheSize` made no difference warm, so it is not changed.

brep-bench runner: `IlcDehydrate=false` and `PositionIndependentExecutable=false` (144 bytes of relocations
instead of 26 MB). **Correction:** upstream has had both since 9 December (bmander/brep-bench #334), and the
board's 3.1 ms start-up already includes them. The local runner profiled here was older. On the board, only the
Aetheris changes above are new.

## Evidence

Median of 31 cold runs, container wall time, and instructions, with STEP compared against the shipped runner:

| Build | `--version` | box | cylinder | cylinder-rim | box − through cylinder |
|---|---|---|---|---|---|
| Shipped (pin, dehydrated, PIE) | 19.9 ms / 88M | 35.4 / 116M | 36.3 / 125M | 30.6 / 99M | 40.7 / 133M |
| Pin, no dehydration | 17.4 / 34M | 31.9 / 62M | 32.2 / 71M | 24.9 / 45M | 35.8 / 79M |
| Kernel changes, no dehydration | 19.0 / 35M | 28.0 / 52M | 24.5 / 42M | 23.9 / 43M | 33.7 / 66M |
| Kernel changes, no dehydration, no PIE | **5.3 / 20M** | **13.0 / 38M** | **9.7 / 28M** | **11.6 / 29M** | **16.2 / 52M** |

`/bin/true` takes 1.2 ms in the same container.

Lane: `affected --include-slow`, 13 projects, 0 failed (Firmament.Tests 4530/4530, CLI.Tests 962 passed, 7 skipped).

## Left

- Start-up is now about 20M instructions, mostly the 14,695 static bases. Fewer types with statics (lambda caches,
  `static readonly` tables) would reduce it. That is a broad change for a few milliseconds.
- Main for a box is still 18M instructions cold, against 1.6 ms warm: the remaining first-use regexes
  (`Regex.Match(input, pattern)` sites) and first-touch of the compile path.
- The bench page reports the binary's size. 54 MB is larger than the 46 MB that shipped.

## Verdict

Meaningful progression. The start-up switches account for most of the table's 2.5–3.7×, and they were already live
on the board. The new part is the kernel changes, compared with start-up held the same ("Pin, no dehydration"
against "Kernel changes, no dehydration"): box 62M → 52M instructions, cylinder 71M → 42M, cylinder-rim
45M → 43M, box − through cylinder 79M → 66M. The rest of the gap to the Rust kernels is the 20M-instruction start
and first-use costs in Main, not the Firmament parse.
