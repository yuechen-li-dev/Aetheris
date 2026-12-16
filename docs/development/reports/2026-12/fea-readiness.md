# Can an engineer use Aetheris for a stiffness decision?

**Yes for bounded comparisons of simple elastic parts. Hold general release of
FEA for engineering sign-off.** The first job worth supporting is sizing a
flat spring, tab or mounting plate to a deflection limit. Keep the user in
control of the geometry, material, idealized supports, loads and acceptance
criteria. The solver should explain which individual answers have evidence.

On 16 December 2026 the Windows Release CLI ran 70 Firmament cases from the
working tree, including the uncommitted layered integration. 61 returned
success, five rejected unsupported geometry, units or load directions,
one underconstrained case failed during iteration, and three U-channel
refinements stalled. The diagnostic scorecard has 12 passes and 20 holds
across 32 checks. The checks mix adverse cases, resolution studies and
engineering assumptions. These counts are neither a defect count nor an
accuracy percentage. No product solver behavior was changed for the study.

## A decision that worked

A 100 × 20 mm A36 strip carries a uniformly distributed 10 N transverse end
force. The test target was 1 mm mean loaded-edge travel. For one proportional
load and a zero clamp, the work-conjugate mean travel is 2U/F. This gives the
same measurement across modes, unlike the largest displacement norm.

| Thickness | Layered 80 × 16 | Shell order 3 | Decision |
| ---: | ---: | ---: | --- |
| 2 mm | 1.2284 mm | 1.2256 mm | Too flexible |
| 2.25 mm | 0.8631 mm | 0.8585 mm | Within target |
| 2.5 mm | 0.6295 mm | 0.6262 mm | Within target |

The shell grids were 16 × 4 for 2 mm and 8 × 2 for the variants. On the
original strip, integrated plate moments matched F(L−x) to within 4.4e−10 N m
at 150 sections across four grids. The separate zero-Poisson axial patch
reproduced 0.250 MPa and 0.000428571 mm. Neither check qualifies point stress
at a restraint. The strip's layered maximum von Mises rose from 65.48 to
78.21 MPa while its mean travel changed by less than 1%.

The same 2 mm strip with the default solid formulation gave 0.157, 0.448,
0.846 and 1.088 mm at 12 × 3 × 1 through 96 × 12 × 4. Three grids would
pick the wrong thickness. Even the first grid balanced force to 7.6e−10 N.
The [elementary beam estimate](https://ocw.mit.edu/courses/2-002-mechanics-and-materials-ii-spring-2004/bc25a56b5a91ad29ca5c7419616686f7_lec2.pdf)
is 1.250 mm. It omits 3D end effects. The layered 80 × 16 run took 0.70 s
including recovery versus 9.07 s for the finest solid CLI run. Single process
times include startup and JSON and are indicative only.

## A decision to withhold

I pulled the [demo plate](../../../../fixtures/InvestorPitch/loaded-plate-native.firmament)
with 1 kN and evaluated signed axial stress at the top of the hole at
mid-thickness. The independent model uses scikit-fem linear 3D bricks on a
radially graded fitted mesh, full clamp, uniform traction and two symmetry
planes. Its energy includes all four quarters. The probe averages two adjacent
one-sided gradients at the same physical point.

| Model | Strain energy, mJ | Hole-top stress, MPa |
| --- | ---: | ---: |
| Fitted, 2,475 DOF | 2.837 | 11.400 |
| Fitted, 15,435 DOF | 2.855 | 11.320 |
| Fitted, 47,523 DOF | 2.861 | 11.241 |
| Aetheris, 24 × 8 × 4 | 2.823 | 6.406 |
| Aetheris, 36 × 12 × 4 | 2.848 | 6.256 |
| Aetheris, 48 × 16 × 4 | 2.853 | 9.152 |
| Aetheris, 72 × 24 × 4 | 2.864 | 10.564 |

The final fitted stress still moved 0.7%. It is an independent numerical
comparison with a polygonal hole. The demo grid underreads
by 43% against that comparison despite energy agreement within 1.4%.
Aetheris selects the first adjacent element at the probe, and the selection
can change with grid alignment. Check multiple physical stations, grid phase
and local recovery before making a claim about peak stress.

Other holdouts showed similar limits.

- The imported STEP's maximum stress went 44.95 → 94.66 → 72.36 MPa.
  The last displacement change was only 1.8%. The maximum may move between
  locations. The CLI summary provides no location to distinguish them.
- The native L-bracket went from 1.823 mm at 2 × 2 order 2 to 2.539 mm
  at 4 × 4 order 3. Three of four U-channel configurations hit 10,000
  iterations. The coarse answer alone has no corroboration.
- For a 0.1 mm ligament the enriched rim peak moved 47.37 → 49.65 →
  52.30 MPa at depths 2, 3 and 4. The last change was 5.34%, while mean
  tip motion changed by 0.03%. The finest nominal local spacing is
  0.15625 mm. The study measures sensitivity. The true peak remains unknown.

## What to build, in order

1. **Make an accepted job trustworthy.** In [solid assembly](../../../../Aetheris.FEA/Mechanics/LinearElasticSolver.cs),
   reactions currently sum all components at each selected node. Splitting
   a clamp into X and Y/Z doubled the reported 100 N reaction with identical
   displacement. Own each constrained effective DOF once. Reject ambiguous
   names before building dictionaries. Two loads named Tip assembled 110 N
   but reported 10 N applied. Check force and moment balance against the
   source, with scale-aware tolerances including zero-net couples. A large
   imbalance must prevent a successful engineering verdict.
2. **Catch invalid assumptions.** Check rank of restrained rigid motions per
   connected component. An X-only clamp under axial pull converged with free
   Y and Z translation. Catch missing loads and loads entirely applied to
   restraints. Explicitly flag excursions beyond linear assumptions. The
   overload case reported 61.4 mm deflection over 100 mm and 3,762 MPa for
   a material with 250 MPa catalog yield. This is an extrapolation. Suppress
   irrelevant reference values. Compression and bending received positive
   tensile [Kirsch](https://doc.comsol.com/6.3/doc/com.comsol.help.models.sme.kirsch_plate/kirsch_plate.html)
   comparisons from the sum of resultant magnitudes.
3. **Bind evidence to the run.** Emit a manifest with input, resource and
   solver hashes, mode, settings, status and owned files. Publish atomically.
   A solid → plate → rejected job in the same directory left the old solid
   deck and the previous successful native result. The demo deck omitted
   48 partial cells and its header warns about the approximation, while
   [CLI JSON](../../../../Aetheris.CLI/CliRunner.cs) drops the exporter diagnostics.
   Keep deck syntax, geometry fidelity and independent execution separate.
4. **Qualify individual quantities.** Add named directional displacement,
   section force and moment, support reactions and localized stress probes.
   Supply position, frame, units, estimated change and a reason for unresolved
   values. Try two refinements plus a shifted grid for sensitive boundaries.
   Begin with 2% for global response and 5% for local stress as configurable
   study thresholds. These are engineering choices, not universal guarantees.
   Compare uncertainty to the user's margin before choosing a design. Route
   compatible thin bending jobs to the plate with explicit consent or warn
   about underresolution. Avoid silently changing support physics.
5. **Expand the useful envelope.** Prioritize slots, multiple openings and
   distributed bearing loads with fitted holdouts. Improve shell conditioning
   on the U-channel before relying on formed brackets. Add a small reference
   set of measured load–deflection curves with documented fixture compliance.
   Defer contact, plasticity, dynamics and general assemblies until the first
   workflow can report a defensible unresolved answer.

## Replay

Use a Release build, Python 3.11 and an isolated environment with the
packages pinned in [readiness_reference.py](../../../../tools/Aetheris.FEA.LayerProbe/readiness_reference.py).
From the Aetheris root run

```powershell
dotnet build Aetheris.CLI -c Release -m:1 -nr:false
$p = 'tools/Aetheris.FEA.LayerProbe'
python -B "$p/readiness.py"
python -B "$p/readiness_reference.py"
python -B "$p/score_readiness.py"
```

The [CLI replay](../../../../tools/Aetheris.FEA.LayerProbe/readiness.py)
writes jobs, sources, reports and package checks to
`artifacts/local/fea-readiness/`. The [scorecard](../../../../tools/Aetheris.FEA.LayerProbe/score_readiness.py)
writes `index.html` and `checks.csv`, exiting 1 on any hold. The reference
uses no CLI solution data. This pass covered local Windows CLI execution,
without Helios, real hardware tests or commercial solver execution.
