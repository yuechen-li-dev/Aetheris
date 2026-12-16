# Perforated sheet under transverse bending

**Use the projected plate for global compliance studies on this class of flat sheets.**
Retain the fitted solid for checking the reduced model. This is a research runner,
with no automatic selection in production. The [earlier study](layered-wall-bending.md)
covered untrimmed panels.

## Setup

[Fixture](../../../../fixtures/Canonical/FEA/ExperimentalShell/perforated-cantilever.firmament)
and [replay](../../../../tools/Aetheris.FEA.LayerProbe/Perforated.cs).
100 × 40 × 2 mm, centered 20 mm round through-hole, E = 200 GPa, ν = 0.3.
Fully clamp the short left face and distribute +1.6 N uniformly in Z over the right face.
Small-strain linear elasticity. Compare the work-conjugate mean loaded-end displacement
`fᵀu / 1.6 N`. All four discretizations use this same quantity, independent of the
location of the largest nodal displacement. A second run removes only the hole.

| Model | How the hole enters | Mechanics and linear solve |
|---|---|---|
| [Layered plate](../../../../tools/Aetheris.FEA.LayerProbe/CutPlate.cs) | Split each cut rectangle into vertical strips at arc crossings, integrate the two material intervals using x = R sin θ, eight angular points and two vertical points. | Five DOFs per node, exact layer stiffness moments, projected transverse shear, diagonal scaling and PCG. Eliminate fully unsupported nodes and the clamp. |
| Aetheris lattice | Production occupancy quadrature on linear bricks | Standard Aetheris solve, Jacobi PCG |
| Aetheris ExperimentalShell | Finite cells with adaptive subcells and fictitious stiffness 10⁻¹² | High-order 3D displacement basis, scaled shifted IC(0) PCG |
| [Conventional solid](../../../../tools/Aetheris.FEA.LayerProbe/FittedSolid.cs) | Four sectors with quadratic edges fitted to the circle, extruded through the thickness | Independent 27-node isoparametric bricks, full 3 × 3 × 3 Gauss integration, 3D isotropic elasticity, direct CSparse Cholesky |

The solid mesh covers the full body. Its grid labels give the number of elements
across the width and through thickness. The plate and solid probes check the
compiled Aetheris fixture against their SI dimensions and properties. These are
specialized discretizations for this experiment, without general STEP meshing.

## Recorded results

Windows, .NET 10 Release, tiered compilation disabled. Single-process sequential
runs. Median of three calls after warm-up, including discretization, assembly,
solution and recovery. Excludes Firmament compilation, CSV output and independent
replays. Existing Aetheris solvers produce more diagnostic and field data than
the two probes. Count is the actual linear system dimension, including prescribed
rows where retained. Timings describe this run and are unsuitable as general
solver rankings.

| Perforated sheet | System size | Mean tip µm | Difference from finest Hex27 | Median ms |
|---|---:|---:|---:|---:|
| Lattice 20 × 8 × 2 | 1,656 | 33.020 | −70.22% | 206 |
| Lattice 40 × 16 × 2 | 5,940 | 67.440 | −39.18% | 1,188 |
| Shell 8 × 4, order 2, depth 2 | 1,377 | 107.782 | −2.79% | 452 |
| Shell 8 × 4, order 3, depth 2 | 3,900 | 110.288 | −0.53% | 8,586 |
| Shell 10 × 4, order 3, depth 2 | 4,836 | 110.483 | −0.36% | 18,177 |
| Plate 20 × 8, raw shear | 895 | 37.702 | −66.00% | 4.95 |
| Plate 20 × 8, projected | 895 | 110.166 | −0.64% | 5.95 |
| Plate 40 × 16, projected | 3,295 | 110.711 | −0.15% | 26.92 |
| Plate 80 × 32, projected | 12,515 | 110.936 | +0.05% | 161 |
| Hex27 8 × 1 | 6,552 | 110.137 | −0.67% | 190 |
| Hex27 12 × 2 | 23,580 | 110.588 | −0.26% | 1,387 |
| Hex27 16 × 2 | 41,040 | 110.747 | −0.12% | 3,045 |
| Hex27 16 × 3 | 57,456 | 110.752 | −0.12% | 36,026 |
| Hex27 24 × 2 | 90,360 | 110.880 | reference | 13,339 |

At roughly 0.65% deviation the 20 × 8 plate ran **32× faster** than the 8 × 1
Hex27 implementation. The 16 × 3 solid spent 33.88 seconds in the direct solver.
The last in-plane refinement changed deflection by 0.121%, versus 0.0048% for
the third thickness element at fixed 16. Treat the solid as a numerical reference.
The final increment is a sensitivity check, not an error bound.

## What matters

- The opening increases mean deflection by 14.6% on the 40 × 16 plate
  (96.626 to 110.711 µm) and 14.7% on matched 12 × 2 solids (96.436 to 110.588 µm).
  Shear projection accounts for the big improvement relative to the raw plate.
  Splitting the same steel into eight equal plies keeps the same 895 active DOFs
  and the same 110.1661262 µm response. This checks invariance only.
- Moving all interior grid lines by (0,0), (½,½) and (¼,⅜) cell widths while
  preserving the ends gives a spread of 0.0443 µm at 20 × 8 and 0.0198 µm at
  40 × 16. Plate area agrees with the analytic mask within 5e-14 relative.
  The 40 × 16 iteration count rose from 447 to 839 at the half-cell shift.
- At the upper surface on the centerline 20 mm from the clamp, longitudinal
  stress was −4.690 MPa for the aligned 40 × 16 plate and −4.692 MPa on the
  finest solid. The shifted 40 × 16 plate reached −4.731 MPa. This one smooth
  sample cannot qualify rim stresses, strength, plasticity or laminate interfaces.
- [CSparse 4.4.1](https://www.nuget.org/packages/CSparse/4.4.1) Cholesky re-solved
  all 38 PCG systems independently. The optional solve observer captures the actual
  constrained and possibly scaled system. Using work avoids mixing coordinates.
  The largest fractional difference in printed deflection was 3.55e-9 or less.
  CSparse is also the primary solver for the 11 fitted solids. Agreement on the
  same matrix checks algebra only. The separate mesh checks modeling error.
- The legacy PCG criterion reported convergence on 14 systems whose recomputed
  residuals exceeded 1e-8 (worst 2.96e-8). The probe flags these rows. Across
  all cases the maximum relative force imbalance was 2.69e-7. The maximum
  measured relative moment error was 2.01e-7 on the plate and fitted solid.
  Maximum work/energy mismatch was 1.57e-7. The existing paths also check
  integrated energy. The plate and fitted solid use algebraic work checks.

Next test local stress around the opening against fitted 3D refinement before
using a plate result for a stress decision. Repeat with an off-center hole and
a narrowing ligament to separate global accuracy from local conditioning.

## Replay

From Aetheris with the .NET 10 SDK and Python 3, run in PowerShell

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
dotnet build $p -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$env:DOTNET_TieredCompilation = '0'
dotnet "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll" --checks
dotnet "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll" --perforated
python "$p/perforated.py"
```

The [audit and viewer](../../../../tools/Aetheris.FEA.LayerProbe/perforated.py)
checks the 49 cases before writing `artifacts/local/perforated/comparison.html`
beside `plate.csv`, `cut.csv` and `solid.csv`. Append `plate`, `cut` or `solid` to
the runner for a partial replay. Use a full replay for comparisons. The real
fixture passed CLI validation, the analytical controls passed and all 51
Aetheris.FEA.Tests passed in Release.

