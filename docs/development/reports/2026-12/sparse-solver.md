# Sparse solver replay, 16 December 2026

FEA and the two Continuum attention experiments now share one .NET 10 PCG implementation.
Element assembly still uses editable ordered rows. After boundary conditions, FEA freezes those
rows into CSR. The thin-wall solver shares that snapshot across all six IC(0) shifts and PCG.
The library takes no runtime dependencies. See the [API and stopping rules](../../../public/reference/sparse.md).

## Thin walls

Baseline was the pre-change FEA binary built at 3b6e951b with the local LayerProbe.
The final replay matched all 40 CSV rows on **every printed non-timing field**, including
iterations, residuals, displacement and cut counts. Times below are milliseconds at
length/thickness 200. Each row uses the median elapsed trial of three after warmup.
PCG time is the solver timer from that trial. Total includes assembly and setup.

| Case | Unknowns | Steps | PCG before → after | Total before → after |
|---|---:|---:|---:|---:|
| Projected plate 24 × 6 | 875 | 880 | 149.85 → 8.38 | 153.28 → 11.82 |
| 3D solid 12 × 3 × 4 | 780 | 5,765 | 2,287.15 → 112.76 | 2,334.60 → 162.02 |
| Cut cell, 156 leaves | 624 | 1,533 | 2,688.20 → 215.92 | 10,981.43 → 8,136.05 |
| Cut cell, 4 leaves | 624 | 1,629 | 2,677.00 → 219.32 | 3,408.10 → 411.05 |

The plate still gives 24.476517 µm. The solid still gives 0.231557 µm.
Changing sparse storage does nothing to repair locking. On the refined cut-cell case,
about 97% of wall time now lies outside PCG. Profile quadrature and assembly next.

**Residual caveat.** The first attempt to require a recomputed relative residual everywhere
failed 4 of 49 existing FEA tests. One IC(0) cantilever hit 10,000 steps with a solver
residual of 3.34e-12 absolute and physical residual 1.76e-7. The separately evaluated
24 × 6 plate residual was 1.074e-8 against the recursive target of 1e-8.
The new library verifies the residual and restarts on drift by default. The FEA adapter
retains its old recursive contract, records the recomputed norm separately and labels
a missed verification in shell evidence. Do not treat historical convergence flags as
verified accuracy. Keep an independent equilibrium check in the perforated-sheet study.

## Grid and load cases

Windows .NET 10.0.15, SDK 10.0.404, Release, tiered compilation disabled.
The benchmark warms each operation, then reports the median of five timed batches.
Two runs on the same machine gave the following ranges for a 64 × 64 Dirichlet
Poisson grid (4,096 rows, 20,224 entries). Workspaces and factors are reusable.
The original FEA solve includes its built-in setup and history collection.

| Operation | Time |
|---|---:|
| Old FEA multiply | 246–251 µs |
| Aetheris CSR multiply | 9.0–9.3 µs |
| [CSparse 4.4.1](https://www.nuget.org/packages/CSparse/4.4.1) multiply | 11.8–11.9 µs |
| [Math.NET 5.0.0](https://www.nuget.org/packages/MathNet.Numerics/5.0.0) multiply | 30.0 µs |
| Old FEA Jacobi PCG | 39.3–39.7 ms |
| Reused Jacobi PCG | 3.27–4.81 ms |
| Reused IC(0) PCG | 3.83–3.84 ms |
| CSparse Cholesky setup + one triangular solve pair | 2.00–2.22 ms + 0.175–0.176 ms |

Both Jacobi solves took 129 iterations and independently measured 7.12e-10 relative
residual. The old solve allocated 55,130,704 bytes per call. Reused serial PCG with
cached delegates and no observer allocated zero measured bytes. CSR freeze took
0.21–0.25 ms and allocated about 620 KB. FEA still allocates snapshots and histories.
On a 128 × 128 grid, CSparse took 12.17 ms setup and 1.02 ms per solve, versus
29.48 ms for IC(0) PCG after setup. Keep direct Cholesky as an external control.

For eight already interleaved loads on 65,536 rows, eight scalar products took
1.178 ms. Register-blocked SIMD took 0.475–0.483 ms. Four workers took
0.132–0.224 ms. Each lane matched its scalar reference exactly. Four doubles fit
one vector here. Parallel scheduling allocated about 1.9 KB on the caller, with
worker allocations unmeasured. This measures products only, excluding packing
and iterative solves. Hardware, scheduling and matrix structure affect the result.

## Replay

From the Aetheris root in PowerShell, with the .NET 10 SDK selected, run

```powershell
$env:DOTNET_TieredCompilation = '0'
dotnet run -c Release --project tools/Aetheris.Sparse.Bench -- 64
dotnet run -c Release --project tools/Aetheris.Sparse.Bench -- 128
dotnet run -c Release --project tools/Aetheris.Sparse.Bench -- 256 --blocks
dotnet run -c Release --project tools/Aetheris.FEA.LayerProbe -- --full
```

For the old FEA comparison, supply an absolute path to the saved baseline DLL
as `-p:BaselineFea=...` before the argument separator on the 64-grid run.
The external packages are confined to the benchmark. Focused Release suites passed
6 sparse, 50 FEA and 178 Continuum tests. Sparse also passed with hardware
intrinsics disabled. A fresh local NuGet consumer compiled and ran the guide example.
