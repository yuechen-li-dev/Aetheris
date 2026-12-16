# Bounded sampling and stress through the ligament

**Keep the subcell information.** A scalar coverage fraction was unreliable
for stiffness near the opening. Four weighted points that preserve the first
and second moments reproduced the original projected plate integration.
For preliminary hotspot estimates, two local splits and a local fit to the
signed stresses were competitive with the longer adaptive run. Keep the raw
field and the refinement check available.

This is a LayerProbe experiment on the [same cantilever](hole-rim-stress.md)
as the [adaptive study](adaptive-rim-stress.md). No production solver changed.
The plate is 100 × 40 × 2 mm isotropic steel with a Ø20 mm circular opening
at midspan, clamped on the left with a 1.6 N transverse force spread over
the right end. The opening moves toward +Y. Six gaps from 10 to 0.5 mm and
three grid shifts give 18 cases. The extra through-thickness controls use
both endpoint gaps.

## What transferred from Oct

Reviewed Oct at 77e48deb, under `Experiments/ContinuumComputabilityBoundary`.
M11 used cell-centered quarter offsets in a 2 × 2 pattern. M12 upgraded only
fractionally covered cells to a 4 × 4 midpoint pattern. Its consequence was
weighted ownership. M15 separately considered a distance band. Aetheris
Continuum also has selective coverage and bounded fallback experiments.

[SampleStudy.cs](../../../../tools/Aetheris.FEA.LayerProbe/SampleStudy.cs)
reproduces the 12 upgraded cells of Oct's 6 × 6 example and includes a
negative control where the initial samples miss a thin material cap. This is
a C# replay of the rule. No Oct build was required.

### A coverage fraction can hide a large stress error

On the same set of active elements, compare the original angular quadrature
with three sampled variants and a compressed representation of the original.
Classify full and void rectangles geometrically. For candidate cut cells,
count lost material and overfilled cells **before** rescuing unanimous
samples with the original integration. Only count definite partial cells
with fractions between 1e-10 and 1 − 1e-10 as misses. Fallback counts
include numerical tangencies. The analytic classifier and rescue are
important experimental controls. These results do not validate an unguarded
sampler for arbitrary geometry.

| Integration on a cut rectangle | False void, coarse | False full, coarse | Worst profile drift, coarse | Worst drift, two splits |
|---|---:|---:|---:|---:|
| Oct selective coverage times whole-element stiffness | 118 | 154 | 14.93% | 14.29% |
| Integrate occupied 4 × 4 subrectangles | 59 | 79 | 10.52% | 19.43% |
| Integrate occupied 16 × 16 subrectangles | 4 | 28 | 1.92% | 5.64% |
| Four points from original integration moments | 0 | 0 | <0.000001% | <0.000001% |

Counts span 576 coarse candidate cells. Drift uses the signed rim L² norm
relative to the original integration at the **same** grid resolution.
Even with rescue, at two splits the 16 × 16 rule gave a worst relative
whole-plate area error of only 7.44 ppm while the worst profile drift was
5.64%. Area alone is a poor decision criterion. Finer grids can expose new
slivers. The 2 × 2 test missed 694 partial cells on the twice-split meshes.

### Four stiffness evaluations per cut

For an affine rectangle with the current projected shear and a constant
section matrix, each entry of B is affine in local coordinates. BᵀCB
therefore requires moments through degree two. Compute total weight w,
centroid μ and covariance LLᵀ. Use the four points μ + L(±1, ±1) with weights
w/4. For subrectangles include the within-pixel variance 1/(3n²) along
each natural axis. The controls compare the complete element matrices
against direct integration, including an explicit subrectangle Gauss rule.

The algebraic points may lie outside the material. Never query geometry,
material properties or stress there. This reduction assumes the current
projected element and constant section. It does not extend automatically
to curved mappings, unprojected shear or heterogeneous in-plane properties.

Across 72 matched mesh pairs at depths 0–3, stiffness evaluations in cut
cells fell from 215,088 to 34,428. The largest drift in the signed profile
was under 4e-8 percent. Median cumulative assembly, solve and recovery time
through two splits went from 220 to 198 ms. These are single local timings,
including computation of the original integration rule in both cases.
The rule point reduction is much larger than the observed time saving.
Times exclude the external check, Python postprocessing and inter-pass
mesh splitting. No claim about end-to-end production latency.

## A bounded alternative for screening

Split all sampled rim cells with one buffer ring and 2:1 balancing.
Use the 1,440 signed hoop samples already gathered by the plate probe.
At each angle, fit a quadratic to the samples within two nominal cell
widths of arc length on either side, rounded to the nearest sample.
Take the intercept. This is postprocessing with no additional unknowns.
The smoothing window is fixed by grid spacing and does not use the reference
solution. The test checks constant and quadratic reproduction. This is
distinct from the Oct coverage test and from enriching the displacement basis.

| Method | Median free DOF | Worst absolute peak difference | Worst profile difference | Worst hotspot shift |
|---|---:|---:|---:|---:|
| Coarse, raw | 3,280 | 12.92% | 18.53% | 14.25° |
| Coarse, fit | 3,280 | 21.16% | 12.47% | 4.00° |
| Two splits, raw | 5,863 | 3.29% | 5.64% | 4.50° |
| Two splits, fit | 5,863 | 2.34% | 3.02% | 2.25° |
| Three splits, fit | 9,060 | 1.94% | 3.33% | 1.25° |
| Prior stress-driven adaptive, raw | 15,513 | 2.22% | 3.77% | 1.75° |

Reference for all 18 cases is the same fitted 90,360-unknown 3D control
used previously. Between two and three splits the largest changes in
fitted peak, signed profile and position were 1.604%, 1.282% and 2°.
The prior adaptive solver still has a stronger stopping test on the raw
solution. A fitted curve can suppress a real peak. The coarse fit shows
this explicitly. Even the third split did not improve every metric.
Use these fits for screening on this geometry only. They do not supply
an error bound or determine convergence.

All 252 sampled plate solves passed the balance checks and recomputed
PCG residual limit of 1e-8. Each was re-solved with CSparse. The largest
absolute pointwise discrepancy normalized by the PCG peak was below 7.2e-9.

## Through-thickness recovery

[SectionStudy.cs](../../../../tools/Aetheris.FEA.LayerProbe/SectionStudy.cs)
captures the signed hoop stress at the two ends and midpoint of each
extruded quadratic brick at every angle. This reconstructs its quadratic
through-thickness stress polynomial. Keep both traces at layer interfaces.
The full and half models at the 0.5 mm gap (12 angular intervals per
quadrant) agreed on the upper traces to within 3.3e-7 MPa.

Integrate the first moment M of the stress about the midplane. For this
symmetric bending test, its linear equivalent is σ(z) = 12Mz/H³, with
surface value 6M/H². Independently reintegrate the captured data by
Simpson and compare with the original two-point Gauss result. The largest
surface-equivalent mismatch was below 1.2e-11 MPa. A third check integrates
the squared nonlinear remainder with three-point Gauss quadrature.
The residual over the whole rim and thickness is about 1.14% of the
3D stress norm on the narrow ligament and 1.07% on the centered case
for the 32 × 3 mesh.

Peak magnitudes in MPa for the 0.5 mm ligament follow. Mesh notation is
angular divisions per quadrant × layers in the upper half. The angular mesh
is focused toward the free-edge sectors.

| Mesh | 3D surface peak | Moment-equivalent peak |
|---|---:|---:|
| 24 × 1 | 23.1331 | 23.5001 |
| 24 × 2 | 22.9410 | 23.5086 |
| 24 × 3 | 22.9005 | 23.5078 |
| 24 × 4 | 22.8891 | 23.5072 |
| 32 × 2 | 22.8865 | 23.4568 |
| 32 × 3 | 22.8459 | 23.4561 |

Compare at the **same angle**, chosen by the 32 × 3 upper surface hotspot.
The aligned adaptive plate is evaluated at that angle too.

| Gap | Angle | Plate | 3D moment equivalent | 3D surface | Surface departure from moment line |
|---|---:|---:|---:|---:|---:|
| 0.5 mm | 91.125° | −23.4651 | −23.4534 | −22.8459 | +0.6074 |
| 10 mm | 95.625° | −7.5518 | −7.5666 | −7.4378 | +0.1288 |

For the 0.5 mm case, 0.607 MPa of the 0.619 MPa difference at this angle
comes from the nonlinearity of the solid stress through thickness. Adding
more integration layers to the current homogeneous first-order plate
leaves the linear kinematics unchanged. The next experiment should test
a through-thickness enrichment or local solid correction that preserves
the section moment. The 3D curve here is a diagnostic. It is not a
plate-only prediction of that correction. The residual changes between
3D meshes and interface jumps remain evidence of discretization error.

For these section runs CSparse orders entire vertical columns using
minimum degree on the planar adjacency graph. All components remain
independent in the full stiffness system. On the narrow 24 × 3 case the
scalar-order run took 181.9 s and the column-order run 15.7 s with a
0.000027 MPa peak difference. The slower sweep was stopped after this
comparison and all 14 section cases completed with the column permutation.
The 24 × 2 and 32 × 2 focused profiles also agree with earlier scalar
captures within 0.0001 MPa. These are individual runs, some concurrent.

## Replay

From the Aetheris root, first generate the [rim controls](hole-rim-stress.md)
and [adaptive captures](adaptive-rim-stress.md) if absent. Existing captures
were reused here. Use .NET 10 and Python 3.

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
dotnet build $p -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$env:DOTNET_TieredCompilation = '0'
$dll = "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll"
dotnet $dll --checks
dotnet $dll --samples
dotnet $dll --section
dotnet $dll --section --fine
python -B "$p/sampling.py"
python -B "$p/section.py"
```

Open `artifacts/local/section/comparison.html`. Choose the gap and solid
mesh to inspect through-thickness profiles. The lower chart keeps the 32 × 3
control fixed for comparing raw and fitted curves. The same folder contains
`quadrature.csv`, `recovery.csv`, `withheld.csv`, `through.csv`,
`traces.csv` and `matched.csv`. Rerun all commands after changing the fixture.

