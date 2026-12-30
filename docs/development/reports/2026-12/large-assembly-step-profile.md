# L3f · STEP import and display costs

## What we timed

Start from [L3e](large-assembly-face-packets.md), Aetheris `8ba640b6` and HeliosCAD `e871a3c`. Use the same three local STEP files. The production replay measures time from file selection through the first shaded part, the current view and **Load all parts**. The native diagnostic runs one definition at a time with `KernelParallel.MaxDegree = 1` and a five-minute display budget. Do not add the native phase times to predict browser latency. The browser overlaps jobs, defers hidden parts and has shorter deadlines.

Sampled .NET stacks pointed to spline evaluation in trim reconstruction and to the boundary integrals used to orient shells. The per-definition timers below use `BuildPerfTrace`, with one baseline run instrumented before the optimizations and one after. Each value sums wall time over all indexed definitions in seconds. Small differences can be noise.

| Native phase | Raspberry Pi 4 | SO101 | CORE One |
|---|---:|---:|---:|
| Surface decoding including primitive recovery | 0.14 → 0.07 | 0.95 → 0.97 | 4.90 → 5.25 |
| Supplied trim parameter checks | 2.80 → 2.27 | <0.01 → <0.01 | <0.01 → <0.01 |
| Reconstruct missing pcurves | 0.62 → 0.53 | 8.60 → 8.58 | 26.34 → 26.99 |
| Shell orientation qualification | 2.53 → 2.61 | 3.76 → 3.69 | 40.07 → 35.98 |
| **Total solid import** | **9.36 → 9.37** | **15.73 → 15.79** | **76.97 → 73.52** |
| Raw face patches | 0.99 → 0.96 | 4.75 → 4.88 | 20.04 → 21.08 |
| Upright triangle repair | 0.024 → 0.008 | 0.38 → 0.30 | 1.97 → 0.40 |
| Shared-edge conformity | 0.83 → 0.78 | 1.40 → 1.12 | 4.56 → 3.39 |
| Flat-face cells | 0.54 → 0.59 | 0.57 → 0.58 | 1.41 → 1.37 |
| Mesh packing | 0.078 → 0.050 | 0.25 → 0.10 | 1.04 → 0.24 |
| **Total display mesh** | **2.50 → 2.41** | **7.37 → 7.00** | **29.11 → 26.56** |

`step.reconstruct` is contained in `step.pcurve-recovery-and-qualification`. The import total also includes topology, validation and work outside the listed phases. Packing includes edge visibility and projection. It ends before the browser bridge.

## What changed

- Supplied rational trims use one in-place basis buffer. An existing dense sample within tolerance is sufficient when checking a distance limit. Periodic shift ranking still searches for the minimum. Spline inversion uses the same grid and avoids repeating the current candidate after clamping.
- A face-local cache reuses basis values and derivatives for repeated quadrature intervals ending at interior knots. The moving iso-curve is still integrated at every node. The cache accepts up to 256 intervals. Partial end intervals remain uncached.
- Curved faces with no angular candidate skip triangle adjacency. When needed, edge ownership tracks usage count and the XOR of incident triangle indices. Only two-use edges can supply a flip neighbour.
- The conformer marks exterior sides with one dictionary pass, preserves original order, rejects distant edges early and avoids allocating split data for untouched triangles. Packing writes directly into the final arrays while retaining index and finite-coordinate checks.

The printer allocated 4.20 GB across supplied trace checks, reconstruction, upright triangle repair, conformity and packing, down from 9.21 GB. These are cumulative allocations on the measured thread, not peak memory. Reconstruction alone fell from 2.35 to 1.42 GB with no wall-time win. An experiment unrolling the low-degree spline evaluator made reconstruction slower on the printer and was discarded.

## Equivalence

All 372 native geometry digests matched L3e, including positions, normals, indices, face ranges and visible polylines. Counts were 143,665 triangles with zero missing faces on the Pi, 1,123,666 with 24 missing on SO101, and 6,576,060 with 27 missing on CORE One. These checks preserve existing omissions. No sampling tolerance, preview deadline or visibility rule changed.

## Production Chrome replay

One run per build, 1440 × 900 with WebGPU. No changes to the Helios scheduler. All times include assembly indexing, worker availability and UI updates. The full time includes waiting for the current view, capturing it and selecting **Load all parts**.

| Assembly | First shading L3e → L3f | Current view L3e → L3f | Full L3e → L3f | Full time saved | Missing faces L3e → L3f |
|---|---:|---:|---:|---:|---:|
| Raspberry Pi 4 | 7.44 → 6.81 s | 23.13 → 21.90 s | 23.38 → 22.16 s | 1.22 s (5.2%) | 0 → 0 |
| SO101 | 6.60 → 6.11 s | 27.11 → 24.66 s | 28.28 → 25.84 s | 2.44 s (8.6%) | 24 → 24 |
| CORE One | 5.88 → 6.24 s | 71.44 → 67.18 s | 116.79 → 109.62 s | 7.17 s (6.1%) | 41 → 41 |

The scheduler borrowed helpers for 2, 3 and 3 jobs respectively. There were no packet or face-batch fallbacks. The printer's selected profile arrived in 1.137 s while another definition was busy. First shading on the printer was 0.36 s slower. Earlier L3d timings were sometimes faster still, so this single replay is evidence of an improvement over L3e on this machine, not a guaranteed gain.

Across the final before/after viewport crops (1,086 × 710 pixels each), only one pixel had a channel difference greater than five levels. The initial and fully loaded L3f views differed by at most one level on each assembly. This checks one camera per file. The Pi still excludes 1,978 standalone surfaces. SO101 still has 12 leaves with no solid and nine partial definitions. CORE One still excludes one standalone surface and has 18 partial definitions. Browser deadlines and floating-point differences can change the gap count relative to native.

## Next bottleneck

The printer still spends about 36 native seconds on shell orientation and 27 on reconstructing missing trims. Several threaded fasteners spend seconds on orientation alone. Instrument the per-component choice between boundary integrals and fallback tessellation, then look for repeated integrations or repeated triangulation across identical geometry. Keep the signed-volume check and report unresolved faces even when a cached result is used.

## Validation and replay

The L3e merge passed `python scripts/test-lane.py affected --include-slow` across 21 projects. For L3f the focused Release runs covered STEP, tessellation, pcurves, spline surfaces and boundary volume (781 tests) plus assembly display (5 tests). The five Playwright STEP review tests passed against the production build. New checks cover a non-manifold side at an upright triangle, a rational trim at a repeated knot and a box carried by six multi-span spline surfaces. The three-stripe replay also matched all 372 serial fingerprints with replies accepted in reverse order. That diagnostic tests data exchange in one process. Browser workers run concurrently.

Use each local input below in place of `$path`. Compare the `digest` field by definition ID between runs. Use a fresh output directory for each build. The timing profile omits packet indexing and output hashing. Timings and allocation counters from separate threads cannot be added to compute peak memory.

```powershell
# Aetheris
$path = "$HOME/Downloads/core_one_assembly.step"
$bin = "artifacts/local/large-assembly/faces-profile"
dotnet build scripts/large-assembly/step-faces.cs -c Release -o $bin
$env:STEP_FACE_PROFILE = '1'
$env:STEP_FACE_LANES = '1'
dotnet "$bin/step-faces.dll" $path 1
$env:STEP_FACE_LANES = '3'
dotnet "$bin/step-faces.dll" $path 1
Remove-Item Env:STEP_FACE_LANES, Env:STEP_FACE_PROFILE

# HeliosCAD with the local production SDK and web build
node scripts/benchmark-step-review.mjs "$HOME/Downloads/raspberry_pi_4_model_b.step" pi-profile 400
node scripts/benchmark-step-review.mjs "$HOME/Downloads/SO101 Assembly.step" arm-profile 400
node scripts/benchmark-step-review.mjs "$HOME/Downloads/core_one_assembly.step" printer-profile 400 Profil
```
