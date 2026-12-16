# Can the plate predict the surface stress without a solid solve?

**Yes for the tested bending family.** At four local splits, fifth order reduced
the worst peak discrepancy across 18 cases from 2.776% to 0.2952%. The median
local solve took 689 ms including the correction. The largest full-rim
difference was still 2.17%. Treat these as comparisons with finite meshes.
The last few tenths of a percent are comparable to the uncertainty of the
[3D control](sampling-and-section-stress.md).

## What the plate predicts

The [probe](../../../../tools/Aetheris.FEA.LayerProbe/EnrichStudy.cs) compiles
the perforated cantilever variants, checks the IR, then uses the existing
projected plate and cut-cell mesh. Geometry, loading and stress extraction
in the probe are specific to this fixture. The material is homogeneous and
isotropic. Transverse traction bends the 100 × 40 × 2 mm plate about its
symmetric midplane. The Ø20 mm hole moves toward the free long edge.
Each gap runs at three grid offsets. Four local splits give nominal rim
spacing 0.15625 mm. No mesh convergence decision is inferred from this budget.

[Warp.cs](../../../../tools/Aetheris.FEA.LayerProbe/Warp.cs) freezes the plate
displacements and rotations. On the same active mesh a second solve minimizes
the 3D isotropic elastic energy over additional displacement fields. The
dimensionless thickness coordinate is t = z/h, where h is half the thickness.
At order five the in-plane displacements add P3 and P5 and transverse
displacement adds P2, P4 and P6. Each Legendre coefficient is an independent
bilinear scalar field. The extra even mode allows relaxation of transverse
normal stress. The clamp fixes all corrections. The uniform end traction
does no work on the zero-mean additional transverse modes.

The drivers are the plate's projected shear and trace of the bending strain.
All even transverse modes receive the normal coupling because the derivative
of each contains P1. Omitting that term for higher modes produced a spurious
25.49 MPa peak in an early 0.5 mm test. A constant-curvature patch on full
and cut rectangles now checks that pure Poisson contraction needs only P2.
The warping solve uses the original circle integration because products of
two bilinear field values exceed the degree covered by the plate's four-point
compression. Neither the 3D data nor an empirical amplitude enters the solve.

For hoop stress, retain the plate's linear term and only P3 and higher odd
terms of the recovered 3D stress. This projects away the P1 contribution of
the transverse normal strain. The reported stress is a moment-preserving
reconstruction. It is not the unmodified 3D constitutive stress or a pointwise
equilibrium certificate. It has zero added membrane force and bending moment
at every sampled angle. The global stiffness and deflection remain unchanged.

## Evidence

Peak absolute hoop stress in MPa, aligned grid. Each model finds its own peak.

| Gap mm | Same plate before | Fifth order | 32 × 3 solid |
|---:|---:|---:|---:|
| 10 | 7.5784 | 7.4503 | 7.4378 |
| 6 | 8.4159 | 8.2758 | 8.2694 |
| 4 | 9.4846 | 9.3300 | 9.3123 |
| 2 | 12.2191 | 12.0150 | 12.0026 |
| 1 | 16.6050 | 16.2618 | 16.2437 |
| 0.5 | 23.4801 | 22.8357 | 22.8459 |

At the **same angle**, 91.125° on the aligned 0.5 mm case, the signed
stress changed from −23.4188 to −22.7798 MPa against −22.8459 MPa.
The worst absolute discrepancy at the matched solid hotspot was 0.409%
across all 18 fifth-order cases. The peak location moved by at most 1.5°
relative to the solid. Centered cases admit both mirror hotspots.

| Splits | Order | Median ms | Worst peak difference | Worst rim L² | Worst section L² |
|---:|---:|---:|---:|---:|---:|
| 3 | 3 | 241 | 0.809% | 3.098% | 2.870% |
| 3 | 5 | 346 | 0.674% | 2.995% | 2.850% |
| 3 | 7 | 549 | 0.651% | 2.924% | 2.850% |
| 4 | 3 | 479 | 0.486% | 2.190% | 1.755% |
| 4 | 5 | 689 | 0.2952% | 2.172% | 1.737% |
| 4 | 7 | 1,033 | 0.277% | 2.125% | 1.733% |

[Comparison code](../../../../tools/Aetheris.FEA.LayerProbe/enrich.py)
evaluates the signed upper-surface profile at 1,440 rays. Section L² integrates
over the rim and the thickness, including the unresolved portion of the solid
field. Each brick retains its own one-sided traces. Five-point Gauss integration
projects the piecewise quadratic reference onto P1 through P7. All relative
norms use the corresponding 3D reference norm. Figures use raw stress samples
with no angular smoothing.

- At four splits, fifth order improved peak and section L² in 18/18 cases.
  Full rim L² improved in 15/18. It worsened by up to 0.0068 percentage
  points on both shifted grids at 6 mm and the half shift at 4 mm. Seventh
  order improved all three metrics in 18/18. Fifth order is a useful
  benchmark default. Seventh order provides an independent order check.
- Across 108 plate and correction pairs, integrated force and moment errors
  normalized to equivalent stress stayed below 2.5e-14 MPa. Recomputed
  relative PCG residuals were below 1e-8. CSparse independently checked
  each plate and correction system. Worst relative difference in scaled
  correction coefficients was 1.67e-7. Repeating the aligned endpoints
  reproduced the same raw surface arrays.
- Median four-split base time was 384 ms, with 307 ms median extra work
  at fifth order. Median system sizes were 15,320 and 21,448 free DOF,
  solved sequentially. The 222,432-unknown fitted quadratic brick controls
  used CSparse column-ordered Cholesky, 43.3–50.8 s, median 45.1 s. The
  median paired timing ratio was 65.8. These individual local timings compare
  two implementations with different solvers, meshes and accuracy targets.
  Some reference solves shared the machine. Plate timing includes mesh
  construction, assembly, PCG, recovery and resultant checks. Fixture
  compilation, independent direct checks and file output are excluded.

## Path into Aetheris FEA

1. **Make stress location explicit first.** [AnalysisResultContracts](../../../../Aetheris.FEA/Analysis/AnalysisIr.cs)
   currently describes stress at an occupied cell center. The existing
   [experimental shell](../../../../Aetheris.FEA/Mechanics/ThinWallFiniteCellSolver.cs)
   already samples t = −1, 0, +1 at occupied in-plane centers. Expose side,
   physical position, patch identity, local frame, recovery method and
   section resultants separately. Keep von Mises distinct from signed
   hoop stress. An opening needs boundary probes even where cell centers
   lie outside the material.
2. **Remove fixture assumptions before solver routing.** Use the compiled
   material, thickness, continuum region, load and constraint selectors in
   an opt-in flat-plate implementation behind [LinearElasticSolver](../../../../Aetheris.FEA/Mechanics/LinearElasticSolver.cs).
   Share cut integration, sparse assembly and reaction evidence. Start with
   symmetric through-cuts, isotropic constant thickness and bending-compatible
   boundary data. Preserve the existing solid default. Explicitly reject
   unsupported load projections, material stacks and topology.
3. **Qualify decisions as well as answers.** Hold out a slotted plate, two
   nearby holes and an off-axis load. Check translation, rotation, load
   reversal, superposition, mesh phase, thickness and independent solid
   convergence. Separate global work and reaction checks from local surface
   convergence. Exercise a sharp corner and a point load as cases where a
   finite peak must not be promised. For bolted brackets add membrane modes,
   bearing loads and joint conditions before treating the result as predictive.
4. **Escalate locally when needed.** Compare mesh and order changes around
   each requested feature. A stable displacement alone cannot certify stress.
   When changes or traction residuals remain large, return an unresolved
   location and a refinement recommendation. Test a local solid submodel
   driven by the global solution next. This experiment does not yet qualify
   local coupling, arbitrary STEP geometry, contact, yielding or fatigue.

## Replay

From Aetheris, .NET 10 and Python 3. Existing focused endpoint references
from the [section study](sampling-and-section-stress.md) were reused. The
intermediate command adds four 32 × 3 controls. The plate executable can run
without any reference captures.

```powershell
$p = 'tools/Aetheris.FEA.LayerProbe'
dotnet build $p -c Release -m:1 -nr:false -p:UseSharedCompilation=false
$env:DOTNET_TieredCompilation = '0'
$dll = "$p/bin/Release/net10.0/Aetheris.FEA.LayerProbe.dll"
dotnet $dll --checks
dotnet $dll --section --fine
dotnet $dll --section --intermediate
dotnet $dll --enrich
python -B "$p/enrich.py"
```

The last command checks the sweep and writes `comparison.csv` and a
self-contained `comparison.html` to `artifacts/local/enrichment`.
Use `--enrich --quick` to exercise the patch and endpoint controls in a
separate directory. No production mode or public API was changed.

