# CTC compile hotspots: per-instance rebuilds and repeated derivations

Date: 2026-12-03

BREPBench timings for the NIST reconstructions:

| Case | Aetheris | Kentron |
| --- | --- | --- |
| CTC-04 | 2.67 s, 206 MB | 0.30 s |
| CTC-03 | 165 ms | 27 ms |

A profile of the runner's own compile path (`CompileForMeasurement`, or `SheetMetalFirmament.Compile` followed by STEP export) on the bench's case files found compile-time facts derived again for every use, and pattern instances handled one at a time. All of the changes below preserve output: each of the five CTC sources exports byte-identical STEP before and after.

## Changes

- **Cavity footprint checks** (`PrismaticSectionStackCompiler`).
  - **Before:** every countersink and counterbore hole built a full section arrangement of every other operation, at every level it spans, to test one disk. That was 97 arrangement builds per CTC-04 compile, about 80 of them from these checks.
  - **Now:** each level band's host is arranged once without any cavity. A cavity whose disk lies inside that host and clear of every other cavity at the band is admitted directly. Removing the other cavities can only shrink the host, so admission is sound. A cavity the shared host does not admit is arranged on its own, as before, so refusals and their diagnostics are unchanged.
- **Point classification** (`ProfileArrangementBuilder`).
  - Each profile loop's curves, endpoint heights and box are prepared once per loop. Points outside the box are classified at once. Previously every query rebuilt the curve array and allocated an array per curve: about 320 MB per CTC-04 compile.
  - Curve pairs whose boxes are apart skip the exact intersection test.
  - Retained fragments are found by id rather than by a linear search.
- **Profile resolution** (`ProfileAuthoringParser`). Polygon and Template expansion read the whole source, not the profile requested, so each now runs once per compilation (`FirmamentSourceSpelling.Memoize`). One CTC-03 compile had expanded its family source seven times.
- **Blind drills.** A composition's planar blind drills are cut in one splice with one validation (`BrepImportedEdgeFinish.DrillPlanarBlindHoles`), when their envelopes keep apart. Drills that come close fall back to being cut one at a time, as before. Face extents are measured once for the whole set.
- **Plan descendants.** Aliasing a feature's wall against the plan's own descendants used a quadratic scan that built a prefix string on every comparison. It now uses an index by face and edge. Countersink lookup by source is memoized.
- **STEP loop orientation.** Each loop's signed area is computed once. Previously every component touching a face traced all of that face's loops, so a plate's outline was traced once per hole in it.
- **Uniform rounding.** The inside test skips faces whose boundary box the ray misses.

## Evidence

Warm, in-process, best of 10 runs on a 2-core container. The "before" figures are the same tree with these changes stashed.

| Source | Before | After | Allocated per compile |
| --- | --- | --- | --- |
| nist-ctc-04 | 985–1,177 ms | 403–422 ms | 956 → 141 MB |
| nist-ctc-05 | 151–184 ms | 185–191 ms | 138 → 106 MB |
| nist-ctc-01 | 52–54 ms | 49–50 ms | 68 → 39 MB |
| nist-ctc-03 | 54–55 ms | 49–54 ms | 59 → 49 MB |
| ctc-03-metric-enclosure | 49–56 ms | 48–51 ms | 57 → 47 MB |

The warm figures understate CTC-03. Repeated expansion cost most on a cold process, where nothing is cached, and the bench runs one cold process per case. These figures do not include cold timing under Native AOT. CTC-05's times are within this machine's noise.

Full Release lane: 7,288 tests passed, 9 skipped, none failed.

## Not done

- Batching only covers planar blind drills. Other per-instance routes still splice one at a time.
- The profile-source memo is keyed per thread. A later concurrent phase needs an explicit compilation context.
- After these changes, the CTC-04 time goes mostly to the junction fillet route: uniform rounding, chamfers, grooves and cap additions. STEP export and parsing come next.

Verdict: meaningful progression. CTC-04 compiles 2.5–2.8× faster with 85% less allocation, and the outputs are unchanged.
