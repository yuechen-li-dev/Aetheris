# Local refinement for the perforated cantilever

**Use the full stress profile to decide when to stop.** All 18 runs had at least
one pair of meshes where the peak changed by less than 2% while the signed profile
still changed by more than 3%. On the centered hole with a half-cell shift the
first refinement changed the peak by 0.2% and the profile by 8.7%.

This is an experiment in [LayerProbe](../../../../tools/Aetheris.FEA.LayerProbe/AdaptiveStudy.cs).
No change to production analysis or solver selection. It reuses the
[perforated-sheet fixture, load and conventional solid references](hole-rim-stress.md).
The 100 × 40 × 2 mm flat isotropic plate has a Ø20 mm opening at midspan.
The clamp is on the left and the right edge carries 1.6 N in +Z. Move the
opening toward +Y. Each of six ligament widths runs with three interior grid
shifts in base-cell units, (0,0), (½,½) and (¼,⅜). Neither the fitted solid nor
the uniform control enters the adaptive decisions.

## What changed

The [local mesh](../../../../tools/Aetheris.FEA.LayerProbe/AdaptiveMesh.cs)
starts at 40 × 16. A leaf splits into four equal rectangles. The grid shift
leaves the ends fixed. A one-cell buffer and recursive 2:1 balancing include
corner neighbors. Empty leaves support neighbor lookup only. Material cells use
the same circle integration and projected-shear plate as the uniform control.
There are five unknowns per unconstrained master. The constrained assembly is
PᵀKP and Pᵀf. A full displacement reconstruction precedes stress recovery.

A hanging node averages the endpoint in-plane displacements and rotations.
For an edge of length h in direction s, its transverse displacement is

    w_mid = (w_A + w_B) / 2 + h (β_B − β_A) / 8

Here β is the rotation component in the edge direction. Integrate w′ = γ − β
with linear β and constant projected shear γ. Both half edges then reproduce
the same projected shear as the coarse edge. For constant curvature, plain
averaging would add opposite spurious shear on the two halves. The runner
checks rigid slope and constant curvature along both axes. This is a
projected transition. The fine and coarse raw bilinear w traces can differ
between the endpoints. The midpoint check alone cannot establish stability
for arbitrary nonconforming meshes.

## Decisions

1. Evaluate signed upper-surface hoop stress at 1,440 fixed rays. Start by
   refining every leaf owning a sample. On subsequent passes mark owners with
   absolute hoop stress above 55% of the current absolute peak, absolute
   pointwise change above 4% of that peak, or absolute radial normal stress
   above 5% of it. The radial term measures one component of free-edge error.
2. Check changes relative to the current mesh. Require ≤2% change in absolute
   peak, ≤2% in peak magnitude of the signed 10° moving mean, ≤3% in relative
   L² norm of the signed profile difference, and ≤3° shift in the moving-mean
   hotspot. Only the centered hole allows mirror-equivalent locations.
3. After a stable pass, split **every sampled rim cell** and require all four
   tests again. Check the actual size at every ray. Reject a decision beyond
   30,000 free unknowns or without confirmation by pass 6 (initial pass 0).
   The budget is checked after assembly and solve. A depth limit or budget
   cannot count as convergence.
4. For this study, withhold one more full rim split after acceptance. Report
   a failure if this independent refinement step fails any change test. It
   uses the same physical model and can exceed the decision budget. Compare
   against the separate 3D discretization only after all decisions.

The signed profile keeps changes away from the maximum visible. The arc
measure reduces sensitivity to which side of a cell interface owns a ray.
No smoothing is applied to the reported raw peak.

## Results

All 18 cases passed in 5 or 6 solves plus the withheld check. The table uses
the aligned runs. Stress values are absolute peaks in MPa. The last two
columns are signed-profile L² differences normalized by the fitted 3D profile.

| Ligament mm | Fitted 3D | Local | Free DOF | Local ms | Uniform ms | Local L² | Uniform L² |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 10 | 7.423 | 7.561 | 22,060 | 829 | 1,160 | 1.81% | 4.05% |
| 6 | 8.257 | 8.416 | 12,825 | 607 | 1,877 | 2.25% | 3.70% |
| 4 | 9.303 | 9.486 | 12,585 | 591 | 1,866 | 2.47% | 3.80% |
| 2 | 12.014 | 12.204 | 17,490 | 983 | 2,443 | 2.55% | 4.11% |
| 1 | 16.257 | 16.585 | 12,730 | 723 | 2,018 | 2.95% | 4.61% |
| 0.5 | 23.198 | 23.465 | 10,465 | 747 | 1,894 | 3.77% | 5.57% |

Across all shifts, the median paired reduction in accepted DOF was 68.1%
(range 54.2–78.5%). Median paired speedup over 160 × 64 was 2.51×
(range 1.40–3.62×). Times are single local measurements, with each uniform
control run first. Count mesh construction, assembly, PCG from zero on each
mesh, recovery and all refinement decisions through acceptance. Exclude
fixture compilation, CSparse cross-checks, file output and the withheld test.
Adding the withheld solve back in gives 1.14× median and wins 12/18
(the audit timer excludes its initial split). Faster coarse uniform meshes
remain useful for deflection alone.

- Profile difference improved in 18/18 cases, from 3.65–5.99% to 1.81–3.77%.
  Raw hotspot location differed by at most 1.75°, arc location by at most 0.5°.
  Tip difference stayed below 0.071%.
- Absolute peak difference improved in 15/18 cases. Uniform won for the 1 mm
  opening clearance at shift (¼,⅜) and 0.5 mm at (0,0) and (½,½). Every accepted
  peak was above the common solid by 0.93–2.22%. This does not establish a
  conservative bound.
- For the aligned 0.5 mm case, the initial peak of 20.200 MPa and 14.25°
  location error became 23.465 MPa and 1°. The withheld mesh gave 23.454 MPa.
  The common 90,360-DOF solid gave 23.198 MPa and the more focused 158,880-DOF
  solid gave 22.886 MPa. That changes the apparent discrepancy from +1.15%
  to +2.53%. Mesh convergence measures a different uncertainty from agreement
  between models.
- Across all withheld checks the largest changes were 0.274% in peak,
  0.126% in arc magnitude, 1.585% in profile and 0.5° in arc position.
  The 123 local meshes include these checks. All had a recomputed PCG
  residual ≤1e-8. The largest CSparse difference anywhere on the rim,
  normalized by the PCG peak, was below 5.15e-9. Relative force, moment,
  energy and cut area errors were below 4.1e-9, 2.2e-9, 7.7e-10 and 7.3e-14.

## Replay

From the Aetheris root with .NET 10 and Python 3, run in PowerShell.
The two rim commands create the independent reference captures. For this run
the existing 92 captures were revalidated, with fresh uniform solves at both
40 × 16 and 160 × 64 checked against the previous profiles.

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
dotnet build $p -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$env:DOTNET_TieredCompilation = '0'
$dll = "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll"
dotnet $dll --checks
dotnet $dll --rim
python -B "$p/rim.py"
dotnet $dll --adaptive
python -B "$p/adaptive.py"
```

Open `artifacts/local/adaptive/comparison.html` and change the ligament,
phase and mesh pass. Hover over a curve to find the corresponding sample.
The adjacent `comparison.csv` and `history.csv` contain the 18 paired runs
and all 123 meshes. For a short independent regression, `--adaptive --quick`
runs only the aligned endpoints in a separate directory without needing solids.

The marking rule targets this known circular rim. It cannot discover an
unmonitored hotspot elsewhere. The next useful test is to separate remaining
plate error from 3D resolution by comparing section moments and surface
stresses on the same refined ligament with through-thickness solid refinement.

