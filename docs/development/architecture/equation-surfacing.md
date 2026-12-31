# Equation-driven surfacing

Keep one source of shape per region. A law owns a designed skin, a fitted spline
can own a measured skin, and a cage owns a sculpt until an explicit conversion.
A derived support carries its source, error evidence and domain. Tessellation,
reflection lines and field previews never confer engineering qualification.

Start with Function and Record values feeding named, rectangular Surface members
of a Concept Struct. Query the authored point through `.At(u,v)`. Let Panel
consume that construction with explicit orientation and optional metadata.
Keep raw Panel ParametricSurface syntax on the same mathematical evaluator.
Use CIR for implicit composition and transition targets. A smooth field width
is not a fillet radius. An implicit target needs an explicit patch and trim
contract before transfer to engineering geometry.

| Stage | Capability | Acceptance case |
| --- | --- | --- |
| S0 | Structural exactness, bounded approximation, independent position and normal checks | Flat impostor from sin(16πu) over [-1,1], polynomial saddle, exhausted refinement |
| S1 | Two-variable typed laws, reusable Concept surfaces, domain queries and Panel consumption | Crown driven by Record and Function, twisted strip, rejected units and invalid domains |
| S2 | Adaptive cubic fitting, sheet STEP product contract and independent reimport | Blade with specified airfoil, chord, twist and stacking. Compare sections, normals and thickness against the laws |
| S3 | Zebra, combs, curvature, deviation and join evidence in a consistent review sheet | Blade and deliberately damaged patches, locate the worst witness |
| S4 | CIR targets and constrained two-support G2 transitions | Blade root and isolated hood-to-flank strip. Compare second jets geometrically along both boundaries |
| S5 | Projected outlines, pcurves, trimming, persistent attachments and gaps | Door, glazing and wheel arch after width and rake changes |
| S6 | Multi-support junctions, patch layout and fairness | Nose meets shoulder. Qualify trims, shared edges, reflection quality and patch complexity |
| S7 | Complete editable body and downstream checks | Rebuild the car, inspect highlights, reimport STEP, attempt offsets and flanges |
| S8 | Analysis and manufacturing consumers | Compare sampled equation, engineering support, finishing paths and analysis boundary |

## Two benchmarks

Use the blade for quantitative checks and `demos/cars/pipeline` for editability
and visual quality. The latter is a Python reference. Fit the named masters
before fitting transitions. In `coupe.py` the nose blend modifies part of the
hood-side blend, and the wheel cut removes part of it. Isolate the two-support
case first (approximately 1.01–1.25 m along the street car, check the active
fields again after every edit). Reserve the overlap for S6. Preserve station
curves, reflection symmetry and view-projected cut intent instead of reconstructing
design intent from the GLB triangles.

## Evidence rules

A low sampled residual alone never proves exactness. Separate algebraic
representation, interpolation bounds, sampled errors, singularities, and visual
review. Inspect seams and knots on each side. Report units, budgets, parameter
location and failure reason. A successful open sheet does not establish a
watertight body or Class A sign-off. Consider quintics when a second-derivative
contract needs them.

## Adaptive cubic construction

Use the source position, two tangents and mixed derivative at each knot crossing.
Each interval contributes two Bezier handles. At an interior knot the shared
value is implicit in the adjacent handles, so a clamped cubic with double interior
knots represents the C1 interpolant in a single tensor net.

For each candidate strip, normalize the varying interval to unit length.
Bound the fourth derivative in that direction and its derivative across the
strip by truncated absolute Taylor arithmetic. Divide the derivative bounds
by 384 to bound the scalar Hermite value and transverse derivative errors,
combining coordinates in Euclidean norm. For strip errors Eu, Ev and transverse
errors Tu, Tv, the cell bound is `Eu + Ev + min(hv Tu, hu Tv)/4`. Here hu and
hv are the normalized knot widths. This follows by applying the two commuting
interpolants in either order. The absolute tangent weights sum to at most 1/4
on a unit span. Split the larger directional contributor at the worst crossing.
Fail on exhausted budget. Use separate interior samples for normals.

Run the [blade check](../../public/firmament/equation-surfaces.md#check-a-twisted-blade)
on the exported sheet. Inspect the same law at 0.005 and 0.0005 mm. The optional
FreeCAD checker includes knot lines and edges as well as independent samples.
Keep the equation, fitted representation and file readback as distinct evidence.

### Twisted blade readback

The synthetic benchmark uses a 120 mm span, quarter-chord stacking, 35° twist
and an 80 to 45 mm chord taper. It tests geometric fidelity only. FreeCAD 1.0.2
read each STEP as one valid open shell with four spline edges. The independent
checker evaluated 135 sections including every knot row. Values below are
maxima over the samples except for the compiler's interpolation bound.

| Budget (µm) | Net | Bound (µm) | Position (µm) | Section thickness (µm) | Normal (°) |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 5 | 34 × 18 | 2.6862 | 0.6375 | 0.5914 | 0.02650 |
| 2.2 | 50 × 18 | 2.1146 | 0.4790 | 0.2756 | 0.02650 |
| 0.5 | 66 × 18 | 0.4401 | 0.0405 | 0.0382 | 0.00346 |

To reproduce, change only `maxDeviation` in a copy and pass the same budget in
millimetres to the checker. The middle run halves the U intervals in the two
outer quarters. That improves the trailing edge but leaves the peak normal
error near the nose unchanged. A position budget alone cannot control highlight
quality. As a negative control, omit `orientation: Back`. The pointwise errors
stay small while the oriented normal check fails by 180°.

## Reflection and curvature experiment

At fixed 0.005 mm position tolerance, add `maxCurvatureErrorPerMm: 0.0001`
to the blade. Compare that with the baseline and with a position-only fit at
0.00042 mm chosen to match the number of control points within one percent.
Run the [surface review](../../public/firmament/equation-surfaces.md#inspect-highlights-and-joins)
and build each copy. Use `scripts/check-equation-blade.py` with the corresponding
`--budget-mm` and the same `--curvature-per-mm 0.0001` for all three STEP files.
The first two should fail that curvature gate. FreeCAD 1.0.2 / OCCT readback
gave the following sampled maxima.

| Fit | Poles | Position (µm) | Reflected ray (°) | Shape error (/mm) | Knot jump (/mm) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Original | 34 × 18 | 0.6375 | 0.04913 | 0.003239 | 0.0002573 |
| Position only, similar net size | 66 × 28 | 0.0405 | 0.006515 | 0.001275 | 0.00005443 |
| Curvature aware | 102 × 18 | 0.1641 | 0.004887 | 0.00009293 | 0.00006926 |

The compiler evaluates analytic limits on both sides of each knot by choosing
the active basis span explicitly. The reader uses OCCT derivatives on a different
grid and approaches internal knots at ±1e-10 in parameter space. The reflected
ray uses a fixed view toward (−0.36, −0.80, 0.48). Visually the zebra images
are hard to distinguish at page size. The reflection error map resolves the
difference. At similar pole count, targeting curvature improves peak reflected
angle by 25% and shape error by 93%, while the position-only fit has smaller
position error and a smaller worst jump. The refined blade retains G1 joins.
Use measured tradeoffs when selecting the next fit.

A first attempt at a loose 0.001/mm curvature target increased the maximum
jump from 0.000257 to 0.000601/mm at a coarse-to-fine boundary. The current
refinement splits the worse side of offending knots and caps the additional
jump against the starting fit. It directs splits toward the dominant tangent
component. Splitting both directions on any mixed term took 102 × 130 poles
on the tight case, with little benefit. The position proof remains the
conservative parent-cell bound after subdivision.
