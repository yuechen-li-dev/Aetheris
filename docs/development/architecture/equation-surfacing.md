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
| S6 | Panel returns and inward thickness | Close a stitched door, preserve the installed gap, thicken the recessed glass |
| S6a | Finite-radius returns and open hems | Hold the physical opening to the rolled nose through AP242 exchange |
| S6b | Multi-support junctions, patch layout and fairness | Nose meets shoulder. Qualify trims, shared edges, reflection quality and patch complexity |
| S6c | Polygonal openings on a shared skin | Recover a missing interior, choose a quad layout and measure extraordinary vertices through AP242 |
| S7 | Complete editable body and downstream checks | Rebuild the car, inspect highlights, reimport STEP, attempt offsets and flanges |
| S8 | Adaptive subdivision of the survey into cubic spans | Compare with a dense body and an equal-budget uniform body after independent STEP exchange |
| S8 | Analysis and manufacturing consumers | Compare sampled equation, engineering support, finishing paths and analysis boundary |

## Two benchmarks

Use the blade for quantitative checks and `demos/cars/pipeline` for editability
and visual quality. The latter is a Python reference. Fit the named masters
before fitting transitions. In `coupe.py` the nose blend modifies part of the
hood-side blend, and the wheel cut removes part of it. Isolate the two-support
case first (approximately 1.01–1.25 m along the street car, check the active
fields again after every edit). Reserve the overlap for S6b. Preserve station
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

### S4 — two-support transitions

The [authoring guide](../../public/firmament/equation-surfaces.md#blend-two-surface-edges)
shows the syntax and the review command. The constant-control surface is cubic in U, quintic in V.
Use the union of both support knot vectors along U. Each boundary restriction and
its first two transverse derivatives are C1 piecewise cubic curves there. Cubic
Hermite reconstruction at the union stations reproduces all three, including
mixed derivatives. In V use a quintic Hermite section with endpoint derivatives

```text
P  = S
Pv = speed Sv
Pvv = speed² Svv + acceleration Sv
```

Each speed must stay positive. The speed and acceleration can vary linearly
along normalized U. In this case the squared speed times the rail curvature
curve is piecewise quintic. Use quintic Hermite reconstruction along U,
with one-sided second derivatives on the union intervals and interior
multiplicity four. Carry the U derivatives of the controls through the product
rule, including the mixed derivative. This reparameterization preserves the tangent
plane and second fundamental form while giving the designer control over the
transition. The shape comparison transports orthonormal frames. A direct
difference of raw second derivatives would reject valid changes of speed.
The fold guard samples each U interval and compares interior normals with the
interpolated rail normals. It is conservative for strongly turning sections.
It cannot prove global injectivity or detect interference with distant faces.

The signed field remains a reference. `SurfaceReview.MeasureField` samples
a CIR evaluator such as `stock.Evaluate` on the realized spline. The land
test detects a 0.5 mm setback error independently of the G2 result. The
coupe target is the original Python field, including gradient normalization
and the cubic smooth maximum in `demos/cars/pipeline/surf.py`. Reusing that
oracle avoids changing the target during porting. No new CIR opcode or
automatic implicit-to-patch layout is involved.

#### Independent readback

Build `blade-root.firmament` and `fender.firmament` in
`fixtures/Canonical/EquationSurfaces` with `aetheris build <file> --out <name>.step`.
Use FreeCAD Python for the first two commands, then regular Python with NumPy
and SciPy. The final command prints the editable fender source. Optimizer
termination can change the last digits across platforms.

```sh
python scripts/check-blend-step.py blade blade.step
python scripts/check-blend-step.py fender fender.step --points points.json
python scripts/fit-coupe-fender.py --compare points.json
python scripts/fit-coupe-fender.py
```

FreeCAD with OCCT 7.8.1 read three valid, separately oriented sheet faces per
fixture. Each row gives the worst result across the two rails. Derivatives came
from the STEP reader at 510 stations plus both sides of each interior U knot.

| Transition | Poles | Samples per rail | Gap (mm) | Normal (degrees) | Curvature jump (/mm) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Blade root | 110 × 6 | 616 | 7.28e-14 | 3.00e-12 | 9.59e-13 |
| Fender | 6 × 6 | 510 | 1.63e-12 | 3.45e-12 | 1.47e-14 |

A flat land can still have a poorly fitted rail. On the blade, keeping the
curvature-aware skin fixed and tightening the platform position budget from
0.005 to 0.00005 mm reduced the worst **internal** jump from 7.885e-5 to
3.9625e-5/mm. Nine V samples initially missed part of the peak. The native
review now takes 65 samples across a quintic and reports 3.9624e-5/mm.
21 of the 53 internal knots still score G1. The two rail results cannot be
extrapolated to all internal knots.

The isolated front fender covers X = 1245–1300 mm on the positive Y side.
It includes 25 mm lands on the hood and flank and stays clear of the wheel cut.
For the 200 mm field width, minimizing RMS alone gave 0.873 mm peak field error
and 0.227 mm RMS. Reweighting toward the worst points brought that to 0.587 mm
peak and 0.255 mm RMS. Errors varied systematically along the car, suggesting
that constant controls were too restrictive. The endpoint-pair fit uses eight
scalars instead of four. It gets the peak field error down to 0.089 mm and
RMS to 0.038 mm. The hood and flank stay within 0.006 mm field residual.

This field is only approximately distance-like. On 11,448 OCCT samples per
face, intersect each blend normal with the original field within ±2 mm. At
those hits, use central differences with a 0.01 mm step for target normals.
The results are sampled normal-line offsets and view-dependent reflections.
They do not bound closest-point distance.

| Fender controls | Poles | Peak offset (mm) | RMS offset (mm) | Normal (°) | Peak reflected ray (°) | RMS reflected ray (°) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Constant | 4 × 6 | 0.6434 | 0.2779 | 2.601 | 3.011 | 1.088 |
| Linear in U | 6 × 6 | 0.0978 | 0.0408 | 0.759 | 0.964 | 0.259 |

To replay the constant control, replace the four pairs in order by
`26.6628277174`, `14.4718009109`, `-13.7102628467` and `18.7096721062`.
The constant fit should miss the tighter highlight and offset gates. The
largest remaining reflected-ray change occurs near (1245, 853.74, 765.51) mm.
Wheel trims and multi-support junctions remain separate work.

### S5 — Project the coupe front wheel opening

The lateral panel covers X = 530–1440 and Z = 165–730 mm. The positive-Y
skin comes from `demos/cars/pipeline/coupe.py`. Solve the field at fixed XZ,
then fit a bicubic height net to the resulting Y coordinates. The independent
outline has centre (985, 333) mm and radius 366 mm. A 4 mm clearance edit
keeps the same support and the same `panel:Fender:edge:trim` identity.

The compiler checks the projected spline coefficients against the Greville
coordinates for an affine graph. The clockwise cut replaces part of the
outer wire. Split at support knots and fit paired quintic UV and XYZ splines
with shared endpoints and tangents. Check intermediate positions against
the projected target and the lifted trace, then run the usual pcurve checks
on export. On the first 36 × 26 support this reduced the edge from 1,986
cubic poles to 646 quintic poles. That support missed the original skin by
0.0733 mm on the enlarged opening, beyond the 0.05 mm edge budget. The
48 × 36 fit passed both cuts.

| Opening | Edge poles | Peak / RMS Y error at edge (mm) | Peak lift after rewrite (mm) | Edge drift (mm) | Absolute area change (mm²) |
| --- | ---: | ---: | ---: | ---: | ---: |
| R366 | 830 | 0.01841 / 0.00903 | 3.88e−8 | 9.16e−10 | 8.08e−6 |
| R370 | 838 | 0.04345 / 0.02125 | 4.75e−8 | 9.35e−10 | 1.04e−4 |

FreeCAD 1.0.2 (OCCT 7.8.1) read, rewrote and reopened AP242. Each read
gave one valid outward sheet face, one closed six-edge wire and zero
misclassifications on an 83 × 59 grid. Both reopened edges stayed within
5e−10 mm of the intended XZ radius at the 4,100 sample locations. Compare
the reopened points to the original field along Y at the same XZ. The
largest retained-skin discrepancy was 0.04509 mm. These are sampled errors.
Exchange drift measures the change between OCCT reads and excludes the
initial skin fitting error.

Run from the repository root with the CLI on PATH. Use FreeCAD's Python
for the middle check with STEP export set to AP242. The final comparison
uses ordinary Python with NumPy and SciPy. Running `fit-coupe-arch.py`
without arguments prints the source for the nominal fixture.

```sh
aetheris build fixtures/Canonical/EquationSurfaces/wheel-arch.firmament --output arch.step
aetheris surface-review fixtures/Canonical/EquationSurfaces/wheel-arch.firmament --panel Fender --svg arch.svg --json
python scripts/check-coupe-arch.py arch.step arch-reread.step --radius 366 --points arch-points.json
python scripts/fit-coupe-arch.py --compare arch-points.json
```

Repeat with `trimOffset: 4mm` in `Panel Fender`, new output names and
`--radius 370`. The native importer still expects a solid. This experiment
covers one open sheet and excludes the wheel return, liner, cuts across
several supports and sewing into a complete body.

### S5b — Door and side glass

`Outline2` publishes a closed polyline in the ordinary curve catalog.
An approximate closed `Curve2` supplies the same line segments with a
separate sketch error budget. Clip directed segments against the rectangular
graph, split its sides at the same crossings, classify the resulting arcs,
then walk the retained wires. The outer loop has positive UV area and an
optional inner loop has negative area. For an internal conic the inner loop
uses four curved spans before adaptive subdivision. The sheet materializer
assigns shared edges and opposite coedges within explicit stitch groups,
and checks the union of both knot partitions before sharing a seam.
The CLI review masks the kept region and draws each trim edge separately.

The reference is the positive-Y side of `demos/cars/pipeline/build.py`.
Keep its rounded door and side glass contours before groove and frit
offsets. Close the lower door by a straight segment at Z = 895 mm where
the front of the support still projects reliably. The glass represents
the whole side aperture on the skin. Pillar, inset, reveal, thickness and
the mirror copy are out of scope. These are separate studies. A single
outline shared across two supports is distinct from sewing the full car.

Use `scripts/fit-coupe-panels.py` with NumPy, SciPy, scikit-image and
matplotlib to regenerate the sources. The default prints the door,
`--frame` the surrounding skin and `--glass` the glazing. Sample the
original field, fit a 47 × 83 door net and a 159 × 49 glazing net, then
insert the central knot and share the boundary column. The two supports
are mathematically subdivisions of a single fit. Only evaluate the glass
fit on its retained region. The graph beyond the roofline is extended
for fitting. A first 95 × 31 glazing fit missed the edge by 0.181 mm.
The finer fit reduced that discrepancy to 0.01043 mm.

From the repository root, build the three `coupe-*.firmament` examples
under `fixtures/Canonical/EquationSurfaces` to `door.step`, `frame.step`
and `glazing.step` in one local directory. Pass that directory to
`scripts/check-coupe-panels.py` with FreeCAD Python (AP242 export),
then to `scripts/fit-coupe-panels.py --compare` with scientific Python.

| Reopened AP242 | Faces / edges | Shared seam (mm) | Peak spatial edge drift (mm) | Peak UV lift error (mm) | Peak Y error at cut (mm) |
| --- | --- | ---: | ---: | ---: | ---: |
| Door insert | 2 / 54 | 682.683 | 5.02e−10 | 1.42e−8 | 0.01061 |
| Surround | 1 / 55 | — | 7.79e−10 | 1.42e−8 | 0.01061 |
| Side glazing | 2 / 56 | 322.382 | 5.42e−10 | 4.05e−8 | 0.01043 |

FreeCAD 1.0 (OCCT 7.8.1) classified all 24,095 grid samples as expected
on each read. Both stitched seams remained single edges, each with two
incident faces. The largest sampled normal change across either seam
was 1.48e−6 degrees. The door boundary agrees with the independent frame
support at the same XZ within 3.2e−8 mm. The sampled outline simplification
error relative to the rounded design curves reaches 0.120 mm in projection.
Direct comparison of both rewritten rims in both directions at 51
stations per edge gave a maximum difference of 3.19e−8 mm. Translating
both door and opening sketches by +10 mm in X without moving the supports
kept the maximum below 3.2e−8 mm. The outline simplification error
is larger than the spline fit and exchange errors. The three metrics
measure separate stages and directions. None is a global bound.

The retained region on each panel must be connected. Reject ambiguous
crossings and disconnected seams. General spline silhouettes, several holes
on one face, non-affine projection, tolerance-based healing, arbitrary patch
junctions and native open-shell reimport remain separate work.

### S5c — Smooth shut lines and recessed side glass

The coupe has two different design dimensions. The door groove follows an
XZ sketch. Glass depth follows the oriented cabin skin. Both are in mm.
The lower door closes at the waist and the pane covers the side aperture
before pillar and frit details. These are open sheets. They omit the door
returns, glass thickness, seals and the rest of the vehicle.

- `Outline2` with `interpolation: PeriodicCubic` interpolates editable stations
  with a C2 periodic cubic. The coupe uses smoothed source contours and
  rounded waist corners. The measurements below start at the authored spline.
- `gap` moves the inside and outside trims by opposite half widths in the
  sketch. A derivative bound checks the local offset radius. The 20 mm
  trial failed before export with advice to reduce the gap or soften the
  corner. The intersection checks include sampling.
- Split the curve where it crosses supports and knot spans. Fit tangent
  continuous UV and spatial curves together. Keep the shared seam across
  supports. The door and frame went from 109 edges in two S5b files to
  15 in one file. The glass went from 56 to 7.
- `recess` fits the inward normal displacement at Greville stations of the
  bicubic master. Transfer the original UV region and check the realized
  support for local folds and a sampled vector error of at most 0.01 mm.

#### Measurements after AP242 exchange

FreeCAD 1.0 with OCCT 7.8.1 read, rewrote and reopened all five files.
Each retained a single shared edge between the two insert faces. The door
surround kept its inner wire. All wires closed and face orientations held.

| File | Design input | Sampled measurement after rewrite |
| --- | --- | --- |
| shutline | 4.2 gap | 4.2000–8.3145 nearest 3D rim distance |
| wide | 6 gap | 6.0000–11.1275 nearest 3D rim distance |
| flush | 0 recess | Reference for both depth checks |
| pane | 3.5 recess | 3.499956–3.500097 normal depth, 0.004345 peak vector error |
| deeper | 5 recess | 4.999937–5.000138 normal depth, 0.006208 peak vector error |

SciPy independently rebuilt the sketch and measured 10,250 reopened points
per door variant. Both half widths held within 4e−8 mm. OCCT measured from
6,150 door samples to the opposing wire. The upper front turn widens in
space where the skin slopes steeply. A constant physical gap would require
a different constraint. Depth used 4,377 UV samples per pane including
edges. Vector error includes tangential displacement.

With `write.surfacecurve.mode=1`, peak sampled spatial edge drift was below
9e−10 mm and UV lift error below 1.2e−7 mm across all five files.
With mode 0, valid sheets still came back, but reconstructed UV curves
missed the nominal door edges by up to 0.00430 mm and the wider variant
by 0.00573 mm. Check pcurves even if the topology passes. These sampled
results cover external exchange. Native open-shell reimport is separate.

#### Reproduce

1. Use `fixtures/Canonical/EquationSurfaces/coupe-shutline.firmament` and
   `coupe-pane.firmament` as `shutline` and `pane`. Copy the door with
   `gap: 6mm` as `wide`. Copy the glass with both recesses changed to
   0 and 5 mm as `flush` and `deeper`. The nominal sources can also be
   generated with `python scripts/smooth-coupe-panels.py` and `--glass`.
2. For each source run `aetheris build <name>.firmament --output <dir>/<name>.step`.
3. Run `scripts/check-smooth-coupe.py <dir>` with FreeCAD Python and AP242
   output. It writes the qualified `-reread.step`, a `-stripped.step`
   negative control, exchange reports and rim probes in that directory.
4. Run `python scripts/smooth-coupe-panels.py --compare <dir>` with the
   scientific Python dependencies from the S5b generator to check offsets.

### S5d — Measure across a shared skin

The door keeps the S5c centre spline and height poles. Set `gapOn: Body.Skin`
on `Body.Perimeter` and choose `PhysicalClearance` or `SurfaceDistance`
with `gapMode`. Resolve the full skin once, including forward references.
Each panel then clips the same pair of fitted rims. Reject a panel that
disagrees with the reference at the sampled edge points, or a recess that
would change the measurement.

On the graph, launch a unit-speed geodesic normal to the lifted centre
curve. Use the surface jets to set both tangential acceleration components
to zero. Refine fourth-order integration by step doubling. Both directions
travel half the gap. This completes the surface-distance construction.

For physical clearance the inner rim stays fixed. At each point on it,
intersect the skin with a sphere of radius `gap` in the normal plane of
the rim. The arriving geodesic and surface normal determine this plane.
Solve for the facing branch starting at the outer geodesic endpoint.
Check for closer returns by measuring sampled points against the other
polyline in both directions. The acceptance threshold is 0.0005 mm on
these chords. The fitted rim position budget is 0.00002 mm per side at
the fit probes. The existing coupled edge and UV fit follows clipping.

#### Coupe results after FreeCAD rewrite

| File | Mode | Nearest 3D distance (mm) | Distance on skin (mm) |
| --- | --- | --- | --- |
| projected | Projected | 4.200000–8.314500 | Unchecked |
| physical | PhysicalClearance | 4.199976–4.200035 | Unchecked |
| surface | SurfaceDistance | 4.199940–4.200035 | Bracketed at 4.199940–4.200059 |

FreeCAD with OCCT 7.8.1 reopened all three AP242 exports with surface
curves enabled. Each retained 3 faces, 15 edges, a single shared seam
and the opening in the frame. Peak sampled edge drift was below 1e−9 mm.
The projected control uses 6,150 door probes. Both measured modes also
use 4,100 surround probes. At each probe the nearest spatial distance
is a lower bound on the shortest surface path. A straight UV segment to
the closest point, lifted onto the reopened untrimmed skin, gives a
candidate upper path. Estimate its length by extrapolating 8, 16 and 32
chord sums and require successive estimates within 1e−6 mm. All values
are sampled numerical evidence. This is no global shortest-path proof.

Reversing the stations retained the physical range to six decimals.
Changing the requested clearance to 6 mm gave 5.999985–6.000034 mm at
the door probes. Selecting only `Body.Forward` as master or requesting
20 mm stopped export. A separate parabolic cylinder regression uses the
closed-form developed length to distinguish the two modes by over
0.02 mm for a 4 mm gap. The coupe alone would make that distinction
difficult to see.

#### Reproduce

Use the S5b scientific Python environment. From the repository root, with
the Release CLI on PATH, create the three inputs under an ignored directory.

```sh
out=artifacts/local/s05d
mkdir -p "$out"
python scripts/smooth-coupe-panels.py --gap-mode Projected > "$out/projected.firmament"
python scripts/smooth-coupe-panels.py --gap-mode PhysicalClearance > "$out/physical.firmament"
python scripts/smooth-coupe-panels.py --gap-mode SurfaceDistance > "$out/surface.firmament"
for part in projected physical surface
do
  aetheris build "$out/$part.firmament" --output "$out/$part.step"
done
```

Run `scripts/check-smooth-coupe.py artifacts/local/s05d --gaps` with
FreeCAD Python configured for AP242. The checker explicitly tests both
retaining and stripping pcurves. Only the `-reread.step` files qualify.
The skin must be a regular C2 graph. These studies cover open sheets,
without thickness, returns, seals or motion.

### S6 — Close a trimmed insert and turn its edge inward

The design face owns the exterior. Existing `thickness` metadata keeps
its sheet behavior until the panel opts into `form: Solid`. All members
of a stitched insert declare the same properties. The compiler builds one
body, validates bindings and checks pcurve reconstruction on every use.
The solid exporter receives that same body. A failed solid never falls back
to a shell. Keep the mating surround in a separate sheet export.

The back is the normal-offset fit from the recessed pane construction.
For simple thickening the back shares the same UV footprint. For a return
advance the insert rim another gauge along the cross-gap geodesics, then
clip the back to that inset. Use the shared full master across panel seams.

A first attempt to fit an entire 6 mm offset skin for the return end missed
its displacement target by 0.012618 mm against a 0.01 mm budget. At 10 mm
the miss reached 0.02103 mm. The end only needs an edge. Evaluate the
surface normal and its derivative along the trim and fit the rail directly.
Following normals on both sides left a 0.770–0.842 mm end strip at 10 mm
depth. Fix the exterior rail and set the strip width along the section
between the two rails. Check the transverse width separately for skew.

Opposing curves can have different knot vectors. Reconstruct their quintic
spans on the union of knot partitions before ruling each strip. A shared
edge carries two UV traces. Reverse both spatial and parametric direction
when flipping a loop. Close only free rims. A computational seam receives
no material wall.

The recessed glass originally passed ordinary solid validation but failed
OCCT’s interference check. Rounding the master poles left slightly different
one-sided normals. Fitting each offset independently separated the back
seam by 1.54e−7 mm. Matching clamped boundaries now share an offset row
at each depth if their original control points and knot vectors agree
and the new poles differ by at most 2e−7 mm. Each patch still has to pass
its own displacement and fold checks. The corrected glass passed the
interference check after the STEP round trip.

#### AP242 witness

FreeCAD with OCCT 7.8.1 opened each solid, rewrote it with pcurves enabled
and reopened one valid closed solid with positive volume in each file.
All four reopened solids passed OCCT’s additional interference check.
Measured values below are in mm. The adjacent reference is an open skin.

| File | Faces / edges | Normal skin thickness | Minimum distance to surround |
| --- | --- | --- | --- |
| thin | 10 / 20 | 0.799939–0.800043 | 4.199976 |
| door | 22 / 44 | 0.799939–0.800043 | 4.199976 |
| deep | 22 / 44 | 0.799939–0.800043 | 4.199976 |
| glass | 10 / 20 | 2.999971–3.000017 | — |

Depth was 6 or 10 mm within 0.000001 mm at 6,006 samples per return.
The end strip measured 0.8 mm within 0.000001 mm along its rulings.
The transverse component reached a minimum of 0.798345 mm on the 6 mm
return and 0.795667 mm on the 10 mm return. Peak sampled trim lift
error after exchange was below 7.1e−8 mm. Native STEP reimport also
preserved all 22 faces on the 6 mm door. The 240 mm depth trial folded
and was refused. Inconsistent gauge, half a stitch pair, mixed sheet and
solid declarations and depth equal to gauge were all refused.

The first offset row supplies the common seam. Swapping declaration order
and matching the exported supports on a 41 × 21 grid changed glass points
by at most 1.39e−7 mm and 6 mm door points by at most 8.4e−9 mm in that
sample. Both reversed models reopened as valid solids. Equivalent geometry
within the fit budget does not imply identical control nets.

#### Reproduce

Run from the repository root with the S5b Python dependencies and the
Release CLI. The scripts only select and check fixtures. Firmament and
the kernel construct the entire body.

```sh
out=artifacts/local/s06
mkdir -p "$out"
for part in thin door deep glass frame
do
  python scripts/smooth-coupe-panels.py --form "$part" > "$out/$part.firmament"
  aetheris build "$out/$part.firmament" --output "$out/$part.step"
done
```

Run `scripts/check-formed-coupe.py artifacts/local/s06` using FreeCAD
Python with AP242 output. Add `--bop` for the slower OCCT interference
checks. `formed-exchange.json` reports the two reads and the measurements.

The general analytic export preflight still warns that containment on
B-spline surfaces is unsupported. The paired trim, topology and external
checks above cover this case. They cannot certify arbitrary self-contact.
This is sharp, idealized geometry. Bend radii, a hem, seals, motion,
thick mating stock and forming feasibility need separate checks.

### S6a — Rounded returns and open hems

The opening stays fixed. The old trim at half the gap would give too much
clearance after rounding. For a bend with outside radius R, place the bend
centre C on the inward offset of the skin. At each opening station Q with
tangent T solve `|C − Q| = gap + R` and `(C − Q) · T = 0` for the two
skin coordinates. Check both directions against spatial chords and clip
the resulting contact line on the two original masters. There is no
per-patch adjustment at the door seam. A zero-gap profile uses the
geodesic setback directly.

The moving frame sweeps a common section over each trimmed segment.
Each quarter uses three polynomial quintic spans. Opposing faces share
rails. The last inside arc absorbs the small offset residual at the inner
skin. The minimum depth of a hem is twice the outside radius. At that
depth omit the straight walls entirely.

A first pass folding back along the local perpendicular reversed the lip
at the upper front corner, even at 1 mm. The local offset there ran out
of room after roughly 0.14 mm. Estimate the direction from nearby oriented
chords of the whole contact rim with a compact radial weight, projected
into the local tangent plane. Preserve the specified leg length along
that direction, allow skew and reject local reversals, excessive skew,
crossing rulings and sampled approaches to the inner skin. Keep the input
outline intact. Longer legs can still collide with remote parts of the
same insert. These are geometric checks on an open hem. Tool access,
strain, bend allowances, a crushed hem, inner panels and motion remain open.

#### Reproduce

Use the S6 environment and a fresh output folder. Generate the original
surround together with the two inserts. `round` is the 6 mm return and
`tight` is a 3.2 mm deep open hem with a 6 mm leg. `--form hem` also
generates a deeper 6 mm channel with an intervening wall.

```sh
out=artifacts/local/s06a
mkdir -p "$out"
for part in frame round tight
do
  python scripts/smooth-coupe-panels.py --form "$part" > "$out/$part.firmament"
  aetheris build "$out/$part.firmament" --output "$out/$part.step"
done
```

Run `scripts/check-bent-coupe.py artifacts/local/s06a tight round --bop`
with FreeCAD Python configured for AP242. The checker uses FreeCAD to
rewrite and reopen the solids, inspect every coedge, fit circumradii through
three section samples, measure the folded leg and query the distance
from the surround to the entire solid. Each probe row gives X, Y, Z and
the nearest 3D distance in mm. The perimeter sampling is finite.

#### AP242 results

The 0.8 mm skin used a 0.8 mm inside radius, with the same surround as
the sharp door. FreeCAD reopened the rounded return (34 faces, 68 edges)
and open hem (46 faces, 92 edges) as single closed solids. Both passed
the additional interference check. Aetheris reimported the originals
and FreeCAD rewrites with those same counts.

The two models share the first bend. Both measured 4.199992–4.200049 mm
at 779 probes on the opening. The separate whole-shape distance query
returned 4.200000 mm to six decimals. These are numerical observations,
not an exact lower bound or a fabrication tolerance. The reference frame
is still an open sheet. The sampled three-point inside radii ranged from
0.799342 to 0.800317 mm and the outside radii within 0.000001 mm of 1.6 mm.

The hem leg stayed within 0.000002 mm of 6 mm along its rulings.
The shortest distance between the two rails of a folded strip was
4.392802 mm at the upper front corner. A single ruling projected
perpendicular to its starting edge tangent reached 3.602939 mm.
Those are different quantities. Neither establishes how much material
would capture a separate inner panel.

### S6b — Reconstruct the street coupe's front corner

The nose modifies the hood to flank transition on the positive Y side of
`demos/cars/pipeline/coupe.py`. The witness spans X 396–536 and Z 604–721 mm.
The wheel cut is clear of it. `scripts/fit-coupe-junction.py` solves for Y
on the original field and fits a common cubic perimeter using only exterior
samples. Restricting that spline to eight rectangles gives compatible edge
derivatives. The middle 84 × 65 mm is missing. All 8,925 independent test
stations inside it have contributions from the three fields.

The [Firmament fixture](../../../fixtures/Canonical/EquationSurfaces/coupe-junction.firmament)
keeps those eight surfaces and 49 guide heights. `SurfaceJunction` constructs
the ninth patch at build time. It transfers the first three control rows
at each boundary with the physical span ratio, including the single-span
Bézier case. It refuses incompatible corner data before solving. Aetheris.Sparse
solves the remaining scalar heights. Integrate squared second or third
derivatives of graph height over the projected domain with four Gauss
points per span per direction. Use the geometric mean knot spacing as the
unit of length. The full fill has 15 × 13 poles and 63 free heights. The
coarse option has 9 × 8 poles and six free heights.

JudgmentEngine has a narrow job. The two free fits minimize bending and
third derivative variation respectively. With guides, three more trials
add mean square guide attraction with weights 1, 32 and 1024 to the latter.
Reject a trial on a failed G2 rail or excessive peak guide miss. Among
eligible fits maximize

```text
1 / (1 + width * height * (normalVariation + 0.25 * rayVariation) + rmsGuideError / maxGuideError)
```

Omit the last term for an unguided fill. Variations are RMS second differences
per square mm along both projected axes, six intervals per knot span, for
unit normals and the fixed review eye's reflections. These weights express
a preference. A purely smoothness-based choice preferred the unguided shape
even when guides were available. The sparse solver owns geometry. Judgment
chooses among candidates with the same pole budget and preserves the scores
and refusal reasons in `review.junction`. The author still chooses the
layout and outer supports.

#### Exchange and highlights

FreeCAD 1.0.2 with OCCT 7.8.1 opened and rewrote the AP242 sheet. Both
copies passed shape and BOP checks with nine faces, 12 two-face edges,
12 perimeter edges, 16 vertices and 36 pcurves. Maximum sampled pcurve
lift error was 3.18e-11 mm or less. Across 3,244 seam stations on the
rewrite, including knots and their two sides, the largest observed values
were 3.20e-11 mm separation, 3.60e-10 degrees normal mismatch, 3.15e-12/mm
shape operator mismatch and 7.00e-10 degrees reflected ray mismatch.
The two zebra light fields show no visible step at a join. An oblique
projected cut crossing the lower left four-way vertex also survived with
four faces, four shared edges, 16 pcurves and 3.23e-8 mm peak lift error.
Its area changed by less than 1e-9 square mm.

The independent check evaluates the exchanged poles at an offset 177 × 153
lattice against the original Python field. Heights compare Y at equal X,Z.
The first eye matches surface review. Two more eyes test sensitivity to
view direction. Values below are sampled on the interior fill only.

| Case | Selection | Peak height error (mm) | Peak ray error, first eye | RMS, first eye | Worst of three eyes |
|---|---|---:|---:|---:|---:|
| Coarse, 49 guides | Tight | 0.008445 | 0.06712° | 0.01713° | 0.07404° |
| Full, rails only | Variation | 0.011177 | 0.06404° | 0.02190° | 0.06404° |
| Full, 49 guides | Tight | 0.000832 | 0.01412° | 0.00228° | 0.01661° |
| Centre guide +0.03 mm | Close | 0.016569 | 0.12405° | 0.02286° | 0.14777° |
| Same error, tolerance 0.005 mm | Tight | 0.028239 | 0.29476° | 0.04057° | 0.32844° |

The clean fill's largest three-eye deviation was at X 493.00, Z 684.73 mm.
Across all nine patches it reached 0.02072° at X 396.92, Z 720.77 mm on
the outer ring. A perfectly joined perimeter can enclose a visibly wrong
surface. Tightening the guide tolerance when measurements are unreliable
can worsen the highlights. The ordinary 0.04 mm budget rejected Bending
on the clean full case (0.08260 mm guide miss). A 0.000001 mm budget
rejected every candidate.

#### Replay

From the repo root with NumPy, SciPy and Matplotlib, the built CLI on PATH
and `FREECAD_PYTHON` pointing to FreeCAD's Python, run in PowerShell 7.

```powershell
$out = "artifacts/local/s06b"
New-Item -ItemType Directory -Force $out | Out-Null
python scripts/fit-coupe-junction.py > $out/corner.firmament
python scripts/fit-coupe-junction.py --coarse > $out/coarse.firmament
python scripts/fit-coupe-junction.py --unguided > $out/unguided.firmament
python scripts/fit-coupe-junction.py --crop > $out/reveal.firmament
foreach ($name in "corner","coarse","unguided","reveal") {
    aetheris build $out/$name.firmament --output $out/$name.step
    aetheris surface-review $out/$name.firmament --surface Body.Corner --json > $out/$name.json
}
& $env:FREECAD_PYTHON scripts/check-coupe-junction.py $out/corner.step $out/coarse.step $out/unguided.step
& $env:FREECAD_PYTHON scripts/check-coupe-junction.py --crop $out/reveal.step
python scripts/review-coupe-junction.py $out/coarse.occt.json $out/unguided.occt.json $out/corner.occt.json --plot $out/junction.png
```

For the last two rows change the central guide at row 4, column 4 from
811.73535678924 to 811.76535678924 mm. Repeat the full run at each tolerance.
The trimmed specimen uses existing projected trimming. Check the parent
seams including the retained intervals. Exclude the cutaway from the full
grid comparison.

This establishes one aligned four-sided cubic construction on the coupe.
Arbitrary N-sided holes, extraordinary vertices, unrelated tangential knot
layouts, automatic patch partitioning, G3 and a closed vehicle remain open.

### S6c — Polygonal openings and automatic quad layout

[Street coupe fixture](../../../fixtures/Canonical/EquationSurfaces/coupe-opening.firmament).
Remove an oblique six-sided area enclosing the earlier 84 × 65 mm blank.
Repeat with an eight-sided outline that turns inward at the shoulder.
Keep the original Python field, outside measurements and comparison grid.
The new examples use 81 independent guide stations. Comparisons to the
unguided version isolate their contribution. Comparisons to the previous
rectangular case also change the domain, constraints and station count.

#### Construction and decisions

1. Validate the projected polygon and normalize winding and start corner.
   Consider a direct quad or a radial layout on convex polygons. On reentrant
   polygons try up to eight deterministic ear orders. Use the kernel planar
   triangulator and merge convex cells, using direct quadrilaterals when
   possible. Otherwise split all cell edges at their midpoints and connect
   them to interior hubs. Shared midpoints avoid T junctions.
2. Reject folded and narrow quads. JudgmentEngine compares the worst
   projected corner quality `2 cross(a,b) / (|a|² + |b|²)` with penalties
   for patch count and hub valence beyond six. The selected layout and all
   scores appear under `review.opening`. This is a bounded search.
3. Lock any coefficient whose tensor basis support reaches beyond the
   opening. Test the entire rectangle against the rim, including reentrant
   edges. The remaining basis functions vanish through second order outside
   the opening. When none are free, halve both knot spacings by knot
   insertion within the span budget. The sparse S6b fairing solve uses an
   irregular index mask and the same candidate ranking. A station constrains
   a height at a physical location in the projection plane.
4. Export a trimmed outer frame and local trimmed restrictions of the
   recovered cubic. Insert knots to expose each sector's bounding rectangle.
   Measure the original master against the fill on the rim and the actual
   neighboring restrictions on each interior segment. Verify these joins
   before sewing. Reuse spatial edges with a separate UV trace per face.
   An extraordinary vertex is an ordinary multi-face point on the regular
   graph. No parametric pole collapses at the hub.

#### Measured results

FreeCAD 1.0.2 with OCCT 7.8.1 read, checked, rewrote and rechecked
each AP242 sheet. The checker verifies incident face count at each interior
vertex and samples every shared edge 129 times including endpoints.
A second script evaluates the rewritten control nets inside their sector
wires. The reference uses the original Python field and three review eyes.

| Opening | Fill quads | Shared edges | Free heights | Peak Y miss | Peak reflected ray error |
|---|---:|---:|---:|---:|---:|
| Six sides, unguided | 6 | 18 | 96 | 20.476 µm | 0.08000° |
| Six sides, guided | 6 | 18 | 96 | 0.455 µm | 0.00852° |
| Eight sides, concave, guided | 3 | 10 | 90 | 0.797 µm | 0.01682° |

The six-way hub is at X 466, Z 662 mm. The guided fills cover 15,824 and
15,536 comparison points. All measured G2 joins passed. Across the two
guided examples the largest sampled gap was below 1.4e-10 mm, pcurve
lift below 4.9e-8 mm, reflected mismatch below 9.1e-11 degrees and shape
operator mismatch below 2.7e-13/mm. The full 27,081-point comparison still
peaks at 0.02072° on the surrounding skin. Changing hidden placeholders
from 800 to 950 mm produced byte-identical STEP on this build.

An initial single ear order chose 18 quads for the concave cut. The best
direct pairing found by changing ear order uses three. Worst projected
quality rose from 0.16 to 0.54. Total exported control points including
the frame dropped from 2,721 to 1,332. Across the same 27,081 locations,
the two rewritten sheets differed by at most 6.6e-11 mm and 4.1e-11°
in reflected direction. The layout can therefore change substantially
without changing the highlights at this resolution.

All 62 regular polygons with 3 through 64 sides passed CLI review on a
100 mm square XY bilinear skin, height 10uv mm, radius 43 mm at (50,50).
For independent exchange, use XZ as the plane with Back orientation.
FreeCAD preserved the three-way centre of the triangle and the 61-way
centre of the 61-sided ring. The latter had 183 shared edges and a peak
sampled ray jump of 9.36e-12 degrees. The 64-sided ring paired directly
into 31 quads with 94 shared edges. High valence is a stress test. These
examples also expose a limitation of the layout heuristic. It can accept
a large radial fan when alternative partitions contain worse slivers.

#### Replay

Use the S6b Python dependencies. Run from the repository root with the
current CLI on PATH and FreeCAD Python in `FREECAD_PYTHON`.

```powershell
$out = "artifacts/local/s06c"
New-Item -ItemType Directory -Force $out | Out-Null
python scripts/fit-coupe-opening.py > $out/corner.firmament
python scripts/fit-coupe-opening.py --concave > $out/concave.firmament
python scripts/fit-coupe-opening.py --unguided > $out/unguided.firmament
python scripts/fit-coupe-opening.py --placeholder 950 > $out/poison.firmament
foreach ($name in "corner","concave","unguided","poison") {
    aetheris surface-review $out/$name.firmament --surface Body.Repair --json > $out/$name.json
    aetheris build $out/$name.firmament --output $out/$name.step
}
Get-FileHash $out/corner.step,$out/poison.step
& $env:FREECAD_PYTHON scripts/check-coupe-opening.py $out/corner.step $out/concave.step $out/unguided.step
python scripts/review-coupe-junction.py $out/corner.occt.json $out/concave.occt.json $out/unguided.occt.json
python scripts/review-coupe-opening.py $out/corner.occt.json $out/concave.occt.json --plot $out/patches.png
```

This covers one simple 3–64 sided interior polygon on a common cubic graph.
A loop of unrelated trimmed surfaces in space, curved rim segments, holes
within holes, non-graph overhangs and automatic layout over a whole vehicle
remain separate work. The guide tolerance and sampled seam thresholds do
not certify G3, styling acceptance or manufacturing offsets.

## S7 · Claude mobile as an editable survey

The original `demos/cars/pipeline/coupe.py` evaluates a smooth field in
metres. `scripts/fit-coupe.py` takes a survey along rays from
(2210, 0, −1000) mm through the XY plane. It continues the side, nose and
rear below the sill without the original floor intersection so a ray can
start inside. The traced boundary cuts four wheel arches and ends at the
cladding, 60 mm above the original floor function. This leaves 10 mm
beyond the floor blend. The front ducts moved up 20 mm after the
boundary checker caught a crossing on the left.
The roof and body lie on one chart, so changing the crown does not require
refitting pairs of panels along a window edge.

`fixtures/Canonical/EquationSurfaces/claude-mobile.firmament` contains
all the survey inputs. Python is only needed to repeat the original survey
or run the independent checks. The author can change proportions, track,
wheelbase and a Function-driven lift law before editing local stations.
The angular and profile stations for the tyres, rim lips, brake discs,
hubs, split spokes, calipers and liners are explicit too. Mirror shells,
handles, exhausts, louvers and simplified cabin furniture use the same
spatial station interpolator.

The original dense body interpolates 481 × 269 samples after reflection, with a 483 × 271
cubic control net. This is a dense design reference. It would be tedious
to hand-fair the poles. A natural end condition on each row and column
makes the joins across internal, simple knots C2. Each of the sixteen
inlays is another trimmed face on the identical support. A shared edge
between two different faces needs a SURFACE_CURVE even when both use the
same support. Only two uses on one face describe a periodic seam.

The regions are flush. Their polygonal station outlines have spline lifts
and piecewise linear UV traces. The controls for physical panel clearance,
open hems, returns and recessed inserts on smaller patches do not
automatically carry over to this whole-car partition. The car is a surface
study. Wheel and cabin sheets are separate, with no solid, mechanism,
contact, stamping or manufacturing qualification. Paint, striping and
pupils in the review are shader treatments. The STEP contains geometry.

### Replay

Run the following from the repository root after creating the local
output directory. The survey uses NumPy and SciPy alongside the original
demo modules. The independent checker uses FreeCAD Python with Part.
Review also needs Pillow, ModernGL and a desktop OpenGL 3.3 context.

```text
python scripts/fit-coupe.py artifacts/local/s07/rebuilt.firmament --uniform 480 134
aetheris build artifacts/local/s07/rebuilt.firmament --output artifacts/local/s07/car.step
<FreeCAD Python> scripts/check-coupe.py artifacts/local/s07/car.step
python scripts/review-coupe.py artifacts/local/s07/car.occt.json
```

The checker reads the AP242 export, tries a −0.8 mm surface offset on
the 17-face coachwork and a 12 mm straight extrusion from a single sill
edge, then writes and reads AP242 again. On FreeCAD 1.0.2 with OCCT 7.8.1
both probes returned valid shapes. The latter spans about 44 mm of sill.
A full bent flange would need a separate design. The revised car with
a 2500 mm wheelbase and 25 mm roof lift also opened with 141 valid faces.
The centre station measured 1299.09658 mm and the axle X stations were
1009.22131 and 3509.22131 mm.

### What changed the highlights

A coarse 321 × 161 survey had 5.26° peak sampled reflection error
against its continued skin. The denser version cut that to 1.32°
on the same grid. Checking the *original* field, including its floor
blend, and adding every trim midpoint exposed another source of error.
The initial 180 mm cut was inside the rear floor blend. Peak estimated
normal distance there was 1.067 mm, with 9.13° of reflection change.
Continuing a clamped approximation to the floor inside the ray solver
reduced the peak distance to 0.760 mm but made the reflection error
worse at 13.82°. The cladding cut removes that transition from the
exterior chart. Modelling the underside would require its own sheet.

The independent review evaluates the post-exchange cubic nets and
their derivatives, clips the sample grid to the recovered UV boundary
and checks each trim midpoint. The length estimate is the magnitude of
the original field divided by the magnitude of its numerical gradient.
The reflection comparison uses a single fixed viewing direction.
This samples the exterior, including the flush regions. It does not
rate the accessories or certify styling quality from every viewpoint.

### Result on the exchanged nominal model

FreeCAD returned 125 shells, 141 faces, 2400 edges and 3648 pcurves
both times. The coachwork shared 1248 edges. Surface area changed by
0.000128 mm² over 30.013 m². The checker compares this numerical
integral at relative tolerance 1e-10 and separately checks knot sequences,
orientations, validity and pole positions. The largest pole motion was
7.1e-10 mm. The rewrite expanded the file from 20 MB to 230 MB by
emitting independent copies of the spline for the sixteen inlays.

| Measurement over 78975 samples | 95th percentile | 99th percentile | Peak |
| --- | ---: | ---: | ---: |
| Estimated normal distance (mm) | 0.00125 | 0.00910 | 0.06143 |
| Normal angle (degrees) | 0.0183 | 0.144 | 1.0063 |
| Reflected direction (degrees) | 0.0270 | 0.219 | 1.5121 |

Four views in `reflections.png` show uninterrupted bands over the
roof and across the door outlines. Bands bunch and reverse around the
arches and at the base of the windscreen. The largest sampled reflection
difference was at (3796, 953, 426) mm on the rear flare.
Improving that area calls for local fairing against the original design
and a smaller support layout before any claim of Class A quality.

## S8 · Adaptive patch layout and stopping point

The nominal coupe now fits 178 × 157 stations on a single C2 cubic
tensor surface. The resulting 177 × 156 polynomial spans share a
180 × 159 control net. Adding individual STEP faces for those spans
would introduce artificial seams, change the body topology and make
the 16 flush regions harder to edit. The existing panel boundaries
remain independent. This layout uses entire knot lines in both
directions. It cannot refine a small island without also subdividing
other spans in the same row or column.

### How the layout is selected

`scripts/adaptive_stations.py` starts from the survey ends and centre.
It refits natural cubic sections and splits each failing span at its
worst original station, taking the maximum spatial residual across
the perpendicular sections. The trial mask includes the material
inside the sill plus three extra samples along the trim. The V axis
reflects every split. A second pass tries removing interior knots,
small third-derivative jumps first, and rechecks each proposed deletion
against all the same stations. The centre stays fixed for editing.
This step runs during survey generation. The compact model embeds the
result, needs no Python at build time and never silently changes its
layout in response to a parameter edit.

The 0.07 mm threshold controls each axis trial. It is neither a global
surface error bound nor a reflection guarantee. The kernel solves the
nonuniform natural cubic interpolation equations once per axis and
applies those factors to each row or column. The resulting interpolant
is exact for the authored compact sample set. The comparison below
checks it against the original field independently.

### Geometry after FreeCAD exchange

All five layouts have 125 shells, 141 faces, 2400 edges, 1248 shared
edges and 3648 pcurves. The comparisons use the same fixed viewing
direction and the same 78975 samples including all trim midpoints.
Distances are first-order normal estimates in mm. Angles measure the
change in reflected direction relative to the original field.

| Layout | Body poles | STEP MB | Peak distance | p99 angle | Peak angle |
| --- | ---: | ---: | ---: | ---: | ---: |
| Dense | 130893 | 20.01 | 0.0614 | 0.219° | 1.512° |
| Uniform | 28620 | 8.93 | 0.8559 | 1.329° | 6.264° |
| Adaptive, 0.070 mm | 28620 | 9.13 | 0.0643 | 0.282° | 1.506° |
| Adaptive, 0.075 mm | 27280 | 8.97 | 0.0782 | 0.288° | 1.506° |
| Adaptive, 0.080 mm | 26163 | 8.84 | 0.0781 | 0.315° | 1.533° |

On a separate grid with different offsets and 171596 samples including
the same trim midpoints, the adaptive peaks were 0.0745 mm and 1.717°,
with a p99 angle of 0.263°. Uniform spacing reached 0.884 mm and
7.346°. It loses the rear light bar's tight turn even though the
result is valid STEP. All five layouts went through FreeCAD exchange and both grids.
The 27280-pole version passed both. The 26163-pole one passed the
second grid (p99 angle 0.294°) and missed the original 0.3° limit.
The chosen layout saves less space but its p99 distance estimate was
0.0278 mm against 0.0485 mm on the smallest passing model. This
sweep establishes no global minimum. Require both grids, with peak
distance below 0.1 mm and peak angle below 2° in addition to p99.

The adaptive model reduces body pole count by 78.1% and whole-car
pole count from 148057 to 45784 including the unchanged accessories.
The FreeCAD rewrite shrank from 230.40 to 56.72 MB. Its maximum pole
movement was 7.03e-10 mm. The adaptive body differs in area from the
dense one by about 67 mm² over 13.22 m². After changing wheelbase to
2500 mm and lift to 25 mm, both measurements survived exchange and
the recovered chart vertices stayed fixed. Both adaptive jobs passed
the offset and local sill tests.

### Replay the comparison

From the repository root, create `artifacts/local/s08`. Generate the
uniform control and dense reference with the same accessories, eye and
trim. Build each source to a STEP of the same stem and run
`scripts/check-coupe.py` with FreeCAD Python on each, as shown for the
checked-in coupe. Run both reviews per output. The comparison plot also
uses Matplotlib.

```text
python scripts/fit-coupe.py artifacts/local/s08/dense.firmament --uniform 480 134
python scripts/fit-coupe.py artifacts/local/s08/uniform.firmament --uniform 177 78
python scripts/fit-coupe.py artifacts/local/s08/car.firmament
python scripts/fit-coupe.py artifacts/local/s08/limit.firmament --axis-mm 0.075
python scripts/fit-coupe.py artifacts/local/s08/coarser.firmament --axis-mm 0.080
aetheris build fixtures/Canonical/EquationSurfaces/claude-mobile.firmament --output artifacts/local/s08/car.step
<FreeCAD Python> scripts/check-coupe.py artifacts/local/s08/car.step
python scripts/review-coupe.py artifacts/local/s08/car.occt.json
python scripts/review-coupe.py artifacts/local/s08/car.occt.json --holdout --measure-only
python scripts/compare-coupe.py artifacts/local/s08/dense.occt.json artifacts/local/s08/uniform.occt.json artifacts/local/s08/car.occt.json artifacts/local/s08/compare.png
```

The uniform control and coarsest adaptive model should fail the original reflection review. To test a
different spacing budget, regenerate with `--axis-mm` and redo both
checks. A spacing change is an approximation decision.

**Stop here for concept surfacing.** The existing highlights and
downstream tests hold up at a fraction of the cost in geometry.
Reopen this work when a real downstream job needs individually
editable low-pole patches, continuous flanges or physical panel gaps
around the full vehicle. No Class A qualification follows from
sampled fidelity to this particular design.
