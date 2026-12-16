# Can a layered plate predict a hole hotspot?

**For this cantilever, use the projected plate for screening and check the stress field under refinement.**
A nearly unchanged tip displacement can coexist with a large local error. The
coarse grid even switches from overpredicting the peak on the centered hole to
underpredicting it as the hole approaches the free edge.

## Experiment

Same [fixture](../../../../fixtures/Canonical/FEA/ExperimentalShell/perforated-cantilever.firmament)
as the [compliance comparison](perforated-sheet.md). The plate is 100 × 40 × 2 mm,
isotropic steel, E = 200 GPa and ν = 0.3. Fix the left short face and distribute
1.6 N in +Z on the right short face. Translate a Ø20 mm through-hole toward +Y
at midspan. Ligament g is the minimum hole-to-edge distance. The center moves
by 10 − g mm. The runner compiles each variant and checks its actual continuum
region before solving. No production solver selection changed.

[Stress recovery](../../../../tools/Aetheris.FEA.LayerProbe/RimStress.cs) samples
1,440 rays 0.25° apart, offset by 0.125° from the axes, counterclockwise from +X.
The narrowest ligament is at 90°. The fitted brick map is inverted along each ray
to compare the same angle. Evaluate the signed circumferential normal stress on
the upper surface from the displacement gradient and the constitutive law.
Report the largest absolute value. The hotspot is compressive. Keep signed curves
for checking the rest of the rim. For the centered hole either mirror hotspot counts.

The gross factor divides the peak by 3 MPa, the intact-section bending stress
`6 F (L/2) / (W t²)` at midspan. This is a finite cantilever in transverse bending.
It has neither uniform remote membrane tension nor a constant net section.

## Aligned grids

The common solid comparator uses 24 quadratic bricks per quarter circumference,
six graded radial divisions, and two quadratic bricks through half the thickness.
A full-thickness control confirmed the symmetry reduction at g = 10 mm. Transverse
motion is even, both in-plane components odd in z. The half model carries half
the end force with in-plane displacements fixed at the midplane. The mesh covers
the full width, including the eccentric opening. The far ends and load face stay fixed.

Peak absolute top-surface hoop stress in MPa, before averaging. Differences refer
to the same 90,360-unknown Hex27 mesh family throughout.

| g, mm | Offset, mm | Hex27 | Gross factor | Plate 40 × 16 | Plate 160 × 64 | Fine difference |
|---:|---:|---:|---:|---:|---:|---:|
| 10 | 0 | 7.423 | 2.47 | 7.558 | 7.688 | +3.57% |
| 6 | 4 | 8.257 | 2.75 | 8.488 | 8.523 | +3.22% |
| 4 | 6 | 9.303 | 3.10 | 9.473 | 9.595 | +3.14% |
| 2 | 8 | 12.014 | 4.00 | 11.690 | 12.291 | +2.30% |
| 1 | 9 | 16.257 | 5.42 | 15.598 | 16.695 | +2.69% |
| 0.5 | 9.5 | 23.198 | 7.73 | 20.200 | 23.442 | +1.05% |

At g = 0.5 mm the coarse plate gives 114.759 µm versus 115.111 µm for the solid
(−0.31%). It predicts the peak at 104.375° versus 90.125° and misses its magnitude
by −12.92%. For the same two solid endpoints the tip changes by just 3.8% while
the peak increases by a factor of 3.13.

## How much is a mesh effect?

- The additional 158,880-unknown solids concentrate angular nodes near ±Y and
  increase the radial and tangential divisions. They give **7.444 MPa** at 10 mm
  and **22.886 MPa** at 0.5 mm. The latter is 1.34% below the common comparator.
  The previous focused solid gave 22.941 MPa. These differences are sensitivity
  checks, not certified error bounds.
- At 0.5 mm, the aligned plate gives 23.442 MPa at 160 × 64 and 23.567 MPa at
  320 × 128. The refined solid's equivalent bending stress, computed from
  `6 ∫ z σθθ dz / t²`, peaks at 23.457 MPa. The fine plate closely follows the
  sectional response. Its apparent agreement with pointwise 3D surface stress
  depends on the reference mesh.
- Check the entire rim. Across the six ligaments and three grid phases, the
  160 × 64 plate's peak differed from the common reference by +0.73 to +3.81%.
  The relative L2 difference of the signed profiles was 3.65 to 5.99%. The
  largest location error was 7.25°. Averaging each signed profile over a
  sliding 10° arc (1.75 mm here) reduced the largest location difference to
  2.5°. An arc average answers a different question from the point peak.
- The plate's discontinuous cell gradients can produce small spikes.
  Retain the raw data and report mesh sensitivity. At the narrowest opening
  the common solid also has a nonzero free-edge radial stress residual
  (1.10 MPa peak). Avoid reading the last digits as physical accuracy.

## Runtime

Median across the six ligament values, one timed call per geometry, aligned grids.
Plate 40 × 16 took 50 ms, 80 × 32 took 263 ms and 160 × 64 took 2.10 s.
The common Hex27 control took 8.48 s. At 0.5 mm the 320 × 128 plate took
18.3 s, versus 21.8 s for the focused 158,880-unknown solid. The plate's cost
advantage narrows with uniform refinement. Test local refinement around the
opening next, with convergence of the rim profile as the stopping criterion.

## Verification and replay

The [audit](../../../../tools/Aetheris.FEA.LayerProbe/rim.py) checks 92 solves.
All 56 plate systems use PCG with recomputed relative residual at most 1e-8.
CSparse independently re-solves each plate system and recomputes its rim profile.
The 36 fitted solids use CSparse as their primary solver. The direct stress
difference is the largest absolute PCG-versus-direct point discrepancy divided
by the peak absolute direct stress. The maximum was 1.47e-8 or less. The same-matrix check isolates algebraic
error. The separate fitted mesh tests discretization and kinematics.

From Aetheris with .NET 10 and Python 3, run in PowerShell

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
dotnet build $p -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$env:DOTNET_TieredCompilation = '0'
dotnet "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll" --checks
dotnet "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll" --rim
python "$p/rim.py"
```

Open `artifacts/local/rim/comparison.html`. The adjacent `comparison.csv` includes
each grid, offset, force and moment balance, energy and area checks, and timing.
Plate suffixes 0, 0.5 and 0.25 denote interior grid shifts (0,0), (½,½)
and (¼,⅜) cells. Solid labels give divisions per quadrant and through the modeled
thickness, with h for half and f for full. Timings are individual runs, with
plate verification timed outside the measured solve. Use a complete replay
before comparison. Partial runs can leave captures from earlier builds.

This experiment uses a single isotropic layer, transverse loading and a flat,
smooth, circular through-hole. It does not qualify fatigue, yielding, anisotropic
laminates, an opening that touches the edge, or general shell geometries.

