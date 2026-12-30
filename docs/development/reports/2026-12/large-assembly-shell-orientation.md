# L3g · Shell orientation and repeated STEP geometry

The baseline is [L3f](large-assembly-step-profile.md), Aetheris `c09b7e24` and HeliosCAD `b2ca5e6`. Same local inputs and replay commands as L3f. Small timing differences may be noise.

## Native diagnostic

One thread, isolated packets, every definition materialized independently, including the duplicates. Seconds summed across definitions, excluding indexing. The production browser overlaps this work across workers.

| Assembly | Definitions | Orientation | Total solid import | Preview mesh |
|---|---:|---:|---:|---:|
| Raspberry Pi 4 | 89 | 2.61 → 2.12 | 9.37 → 7.65 | 2.41 → 2.25 |
| SO101 | 90 | 3.69 → 2.50 | 15.79 → 12.83 | 7.00 → 6.23 |
| CORE One | 193 | 35.98 → 9.68 | 73.52 → 42.83 | 26.56 → 22.94 |

Nine screw definitions accounted for 24.34 s of the printer's original 35.98 s orientation cost. Their long spline faces forced a boundary integral across hundreds of knots for each trim sample. The coarse sign pass now uses the other Green integral on open spline patches when V has more than four times as many spans as U. The existing precision retry and published mass properties retain their original formulation. Higher precision cannot fix a missing pcurve or a loop that fails to close, so those cases go straight to the existing mesh fallback. The sign mesh's extent scan is lazy.

The nine screws now cost 1.12 s for orientation. The first 92832A219 Torx definition went from 3.77 s to 26 ms. Its import and preview still take 1.61 s. Across the printer, 8.06 s of the remaining orientation time is fallback meshing. Reconstruction of missing pcurves takes 23.90 s.

All 372 definition digests matched L3f (positions, normals, indices, face ranges and edges). An independent replay against the L3f binary also matched face alignment, shell qualification and global flips. The approximate orientation volumes changed for 14 shells by at most 2.23 parts per million. These estimates serve only to choose a sign.

## Preview reuse

The viewer already shares one definition across placements. Additional candidates with matching outline hashes are compared by the complete ordered STEP graph, with reference numbers assigned in traversal order within a single document. Unresolved graphs are ineligible. The hash alone never proves identity. The printer has twelve redundant definitions in eight groups. Each duplicate's independently computed display digest matched its sibling. There were none on the other two inputs.

Helios lets the first visible or requested sibling own the work. Only a complete, diagnostic-free preview can supply another sibling. Each keeps its own identity and placements, and hidden siblings can wait for a later view. The editable import and export paths still resolve each original root.

## Production Chrome replay

One paired comparison at 1440 × 900 with WebGPU and an additional printer run. Times include indexing and worker startup. Full load includes waiting for the current view, taking a screenshot and selecting **Load all parts**.

| Assembly | First shading L3f → L3g | Current view | Full load | Time saved | Missing faces |
|---|---:|---:|---:|---:|---:|
| Raspberry Pi 4 | 6.81 → 6.50 s | 21.90 → 18.45 s | 22.16 → 18.69 s | 15.6% | 0 → 0 |
| SO101 | 6.11 → 5.26 s | 24.66 → 20.35 s | 25.84 → 21.37 s | 17.3% | 24 → 24 |
| CORE One | 6.24 → 5.14 s | 67.18 → 48.81 s | 109.63 → 72.58 s | 33.8% | 41 → 27 |

The Pi finished with all 89 parts ready. SO101 had nine partial definitions and twelve unsupported leaves. CORE One finished with 176 ready, 17 partial and all 560 placements shaded. Nine previews were reused. The priority pick completed in 767 ms while two background jobs were still running. No packet or face-worker fallback occurred on any of the three. Shading a placement does not qualify the BRep for editing.

The printer's M3×20 provides a useful scheduling control. The two long flanks are faces 84 and 94. With two lanes, striping by face number sends both flanks to the same worker. In an isolated production replay one, two and three workers took 27.01, 25.53 and 16.31 s after import, leaving 15, 8 and 0 faces missing respectively. Three workers produced 956,982 triangles, matching the native count. Those partial results are not geometrically equivalent.

Before reserving helpers, two whole-printer runs took 83.91 and 84.42 s and both missed 42 faces. An overly broad reservation threshold missed 52. Helios now uses two large rational weight lists (about 1,024 entries each) as a scheduling hint. It holds up to two available background workers during that import. It never waits for a peer or borrows the click lane. This is an empirical heuristic, not a guarantee under load or on smaller machines. The 15 s per-lane preview budget is unchanged.

On the final scheduler an additional printer replay took 72.59 s. Selecting the M3×20 in the completed viewer confirmed it was ready. To inspect the selected part after timing, set `HELIOS_STEP_DIAGNOSE` to a unique substring of its name when running `scripts/benchmark-step-review.mjs`.

Local checks passed in all 21 affected projects with slow coverage enabled, 12 Helios stream tests and five production Chrome STEP review tests.

## Torx thread recovery experiment

The CORE One header identifies Autodesk Translation Framework v15.17.0.0 and ST-DEVELOPER v20.2. That identifies the exporter. It does not establish which geometric kernel originally created a supplier component.

Run the diagnostic from the Aetheris root.

```powershell
$bin = "artifacts/local/large-assembly/thread-probe"
dotnet build scripts/large-assembly/step-thread.cs -c Release -o $bin
dotnet "$bin/step-thread.dll" "$HOME/Downloads/core_one_assembly.step"
```

The probe reads the original rational surfaces using the scoped preservation option. After ordinary polynomial reduction only four flanks still matched, missing the 92832A219 pair entirely. With the original nets, 18 flanks across nine definitions (86 occurrences) matched. No names or entity IDs take part in recognition.

For each open degree-(1,2) candidate it tests repeated rational arcs with an axial translation, checks every weight and pole, and compares the compact evaluator against the original surface at 99 points per span. Across 262,548 samples the largest discrepancy was 1.71 × 10⁻¹³ mm. Shifting one interior pole on each flank by 0.001 mm along the axis defeated every match.

Both 92832A219 supports have six arcs per turn, a right-handed 0.5 mm lead and 21 turns in the **untrimmed** support. The compact evaluator preserves rational axial interpolation inside each sector. An ideal helix at the same polar angle differed by up to about 0.000753 mm in the axial direction. Neither the support's outer radius nor its end stations define finished crest diameter or threaded length.

This is a research probe. A production recovery path would run before rational reduction, preserve the knot mapping and source trims, and verify the opposing flanks, actual cylindrical lands, seam adjacency and runouts before offering a thread feature. No designation, number of starts or fit class was inferred. The benchmark speedup comes from the generic integration, reuse and scheduling changes.
