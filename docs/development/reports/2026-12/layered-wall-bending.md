# Thin walls under bending

**Decision.** Carry the reduced plate forward for flat, untrimmed panels. Keep the full 3D sheet solver as a reference and candidate for local recovery. Test layerwise changes in slope where the thickness contains a strong material contrast. No change to production FEA or language admission.

## What the earlier work measured

- Oct at `77e48deb`, `Experiments/ContinuumComputabilityBoundary/M34`. The supplied circle occupies 16 sites on a 6 × 6 lattice. Geometry, tangent/normal and a scalar coupling weight initialize a directional response. Each update moves 20% toward the self-inclusive neighborhood mean. The residual sums absolute jumps across occupied neighbor pairs. A Python replay matches the four published step-8 residuals to 1e-6. Reaching 1e-8 of the initial mismatch took 375, 397, 358 and 350 steps (horizontal, vertical, diagonal, opposite diagonal). The final range within each field was below 4e-8. The averaging operator conserves the degree-plus-one weighted sum. On this connected graph it tends to a constant. A low mismatch here says nothing about static equilibrium.
- Aetheris [Attention E1](../../../../Aetheris.Continuum/Experiments/Attention/AttentionE1Experiments.cs) used the fields to select a sparse preconditioner for a scalar anisotropic problem. The archived report at `693ed7bb^:docs/development/milestones/continuum/experiments/attention-e1-three-fields.md` found 35 vs 34 and 72 vs 63 iterations at 16³ and 32³ for all fields vs coefficient information. Rerunning the tool reproduced both counts. At 32³, the two-level geometric control needed 47 steps. This comparison did not benchmark tetrahedral elasticity. I did not locate a separate unpublished continuation in either checkout.
- [ExperimentalShell](../../../../Aetheris.FEA/Mechanics/ThinWallFiniteCellSolver.cs) already maps a 2D master domain through a thickness coordinate and supports authored panels and bends. It retains three 3D displacement components with high-order modes. See `dc48533d:docs/release/FEA-SHELL-X1.md` and [Rank et al.](https://doi.org/10.1016/j.cma.2011.06.005). The open question here was how much of that kinematics a panel actually needs.

## Cantilever control

Aetheris `3b6e951b`, local .NET 10 Release, tiered JIT off. [Runner](../../../../tools/Aetheris.FEA.LayerProbe/Program.cs) compiles the native flat sheet witness and the matching box control. Length 100 mm, width 20 mm, A36 catalog properties E = 200 GPa, ν = 0.3. Vary thickness t with tip resultant 0.8 (t / 2 mm)⁴ N so the Euler–Bernoulli estimate stays at 5% of t. Compare work-equivalent mean edge deflection (2U/F or the weighted loaded displacement). The beam estimate omits shear and clamp effects. It is a scale check, not an exact 3D solution.

Deflection in µm. Both plates use 12 × 3 cells. X1 uses 4 × 1, order 3.

| L/t | Beam | Solid 12 × 3 × 1 | Solid 12 × 3 × 4 | X1 | Raw plate | Projected plate | Projected ms |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 10 | 500 | 354.707 | 383.037 | 493.271 | 404.738 | 496.535 | 3.23 |
| 50 | 100 | 12.546 | 12.843 | 96.831 | 15.057 | 97.816 | 7.54 |
| 100 | 50 | 1.783 | 1.796 | 48.227 | 2.141 | 48.839 | 10.73 |
| 200 | 25 | 0.231 | 0.232 | 24.075 | 0.277 | 24.410 | 14.02 |

At L/t = 200, X1 took 10,981 ms (2,688 ms PCG), versus 3,408 ms (2,677 ms PCG) at subdivision depth zero. The projected 260-DOF plate took 311 iterations and 13.24 ms in PCG. The finer 24 × 6 model reached 24.477 µm in 880 iterations. A 4 × 1 trial reached 24.096 µm in 34 iterations. Its close agreement with the coarse X1 result does not imply convergence.

One warm-up and median of three calls. Fixture compilation and I/O excluded. Existing solves include recovery and evidence. The probe includes assembly, scaling, PCG, reaction and energy checks but omits general field recovery. Timings are diagnostic. PCG tolerances are 1e-8 with 10,000 iterations maximum. The CSV residual is the solver's final/initial ratio for existing paths and a recomputed scaled residual for the probe. X1 uses the default shifted IC policy, the plate uses scaled Jacobi. The raw/projected pair holds the DOFs, solver, loading and full quadrature fixed. Only the shear interpolation changes. The solid is the actual production lattice on an aligned, uncut box. No irregular cut-cell speed claim follows.

All four native master cells reported cut even on this unperforated rectangle. Boundary contact led to 156 cut leaves. The depth-zero diagnostic produced four leaves and essentially the same compliance. This control is only valid for known filled rectangles. A safe optimization would prove full material coverage before bypassing refinement. Preserve trim and opening checks.

## What each layer buys

[Plate element](../../../../tools/Aetheris.FEA.LayerProbe/Plate.cs) uses two in-plane displacements, one transverse displacement and two slopes per node. Integrate plane-stress stiffness against 1, z and z² for extension, coupling and bending. Use 5/6 shear correction. On affine rectangles project each transverse shear onto the space of the matching transverse displacement derivative, with full 2 × 2 Gauss integration. See [GetFEM's MITC4 discussion](https://getfem.org/userdoc/model_Mindlin_plate.html). Eight equal sublayers preserve the uniform strip response and add zero degrees of freedom. All interfaces remain bonded.

[Checks](../../../../tools/Aetheris.FEA.LayerProbe/Checks.cs) independently solve the single-mode simply supported plate equations. Across L/t of 10, 100, 200 and isotropic plus two principal-axis orthotropic orientations, all nine pressure tests improved from 4² to 8² to 16². Worst 16² center error was 0.309% against the same plate theory. At ν = 0, moving a 20 N edge load from the midplane to either skin produced opposite 37.5 μm deflections. Reversing a two-ply 3:1 layup reversed the 17.31 μm deflection. Loading its stiffness centroid gave zero bending.

[Layer strip](../../../../tools/Aetheris.FEA.LayerProbe/LayerStrip.cs) isolates thickness using sinusoidal pressure on the top skin, zero traction on the bottom, ν = 0, 0.5/4/0.5 mm symmetric sandwich with 70 GPa skins. The continuum reference propagates displacement and traction through each layer by a 32-term matrix exponential series. A separate linear through-thickness FE refinement with 64 subdivisions per ply agreed within 0.001% in all eight cases. Errors below are signed top deflection errors.

| Half wavelength / t | Skin / core E | One rotation | Independent layer slopes | Slopes + thickness stretch |
|---:|---:|---:|---:|---:|
| 20 | 1 | −0.002% | −0.031% | −0.029% |
| 20 | 10 | −1.275% | −0.016% | −0.010% |
| 20 | 100 | −15.679% | −0.057% | −0.015% |
| 20 | 1,000 | −65.799% | −0.212% | −0.045% |
| 4 | 1,000 | −97.145% | −7.936% | −1.322% |

The slope model uses continuous piecewise-linear axial displacement and common transverse displacement. Stretch adds separate transverse interface displacements. Each uses one interval per ply, without a shear factor. The slope model has five amplitudes for three layers in this one-mode strip. This result motivates testing [zigzag plate kinematics](https://ntrs.nasa.gov/citations/20090007494) on actual 2D meshes. The strip does not establish that result for a panel. IC(0) without a shift hit a nonpositive pivot on the refined contrast-10 strip. Jacobi PCG with recomputed force residuals passed.

## Reproduce from the Aetheris root

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
$d = 'artifacts/local/layer-probe'
New-Item -ItemType Directory -Force $d | Out-Null
python "$p/replay_m34.py"
dotnet build $p -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$env:DOTNET_TieredCompilation = '0'
dotnet "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll" --full *> "$d/full.log"
if ($LASTEXITCODE) { throw "Inspect $d/full.log" }
python "$p/view.py"
```

Use `--checks` for analytical controls alone. Run `dotnet run -c Release --project tools/Aetheris.Continuum.AttentionE1` separately to reproduce the scalar graph comparison. The two focused suites passed 10 non-slow shell tests and 12 Attention E1 tests. The full run writes `full.csv` and the viewer generates `comparison.html`. This is a fixture-specific experiment. It covers rectangular panels and harmonic strips. General laminate input, curved elements, cut openings, junctions, contact, local stresses and strength remain unqualified. Next test a through-hole under bending with several grid offsets, then a finite radius bend against independent refined solid references. Compare displacement, reaction moment, energy and layer stresses away from singularities at matched accuracy.

