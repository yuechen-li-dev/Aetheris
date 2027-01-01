# Equation-driven surfaces

Use a `Surface` in a Concept Struct when a point depends on two parameters.
A surface can locate features or support a Panel. Its equation remains available
even if the display or engineering support uses an approximation.

## Try a crown

The [complete crown example](../../../fixtures/Canonical/EquationSurfaces/crown.firmament)
uses a Record for dimensions, places three stations and builds a solid gauge.
Run these commands in the repository root.

```sh
aetheris inspect fixtures/Canonical/EquationSurfaces/crown.firmament --json
aetheris build fixtures/Canonical/EquationSurfaces/crown.firmament --output artifacts/local/crown-gauge.step
```

The crown law is a Function with two dimensionless inputs and a typed design value.

```firmament
Record CrownSpec { span: Length; halfWidth: Length; rise: Length }
Function Crown(station: Float, across: Float, spec: CrownSpec) -> Point3 =
    Point3(spec.span * station, spec.halfWidth * across, spec.rise * (1 - across * across));
```

Inside `Concept Struct Layout`, bind the law using the model's `Design` Record.

```firmament
Surface Hood {
    parameters: [s, t]
    domainU: [0, 1]
    domainV: [-1, 1]
    from: Crown(s, t, Design)
    representation: Exact
}
```

`Layout.Hood.At(0.5, 0.5)` gives `Point3(300mm, 200mm, 33.75mm)`.
The second parameter is halfway from the crown to the right edge. A normalized
spline evaluator would use 0.75 for that same position. `.At` always accepts
authored parameters, including the endpoints. A parameter outside the declared
interval fails. `.X`, `.Y` and `.Z` return lengths. The exported gauge measures
300 × 15 × 33.75 mm. The construction surface itself creates no solid.

## Fit and inspect a twisted strip

The [twist example](../../../fixtures/Canonical/EquationSurfaces/twist.firmament)
uses a rotating span to define a sheet. `Panel Strip { surface: Layout.Skin }`
consumes the named surface. Set `orientation: Back` to reverse the Panel's
orientation while retaining the original equation.

```sh
aetheris inspect fixtures/Canonical/EquationSurfaces/twist.firmament --json
```

Read `equationSurfaces` for the parameter names, domain, equation, representation
and certificate. To write sheets, put the Panels in a model with no solids.
Each bounded polynomial spline Panel produces one open shell in an AP242
shell-based surface model. This preserves face orientation and writes the four
spline edges with their parameter curves. Multiple Panels remain separate.
Thickness is metadata. To make a solid, supply a separate solid construction.
The solid-only STEP importer cannot reopen free sheets. Analytic ruled cylinders
and rational or trimmed patches are outside this export path.

## Check a twisted blade

The [blade example](../../../fixtures/Canonical/EquationSurfaces/blade.firmament)
is a synthetic test of taper, camber, thickness, twist and stacking. The signed
section coordinate `r` sweeps the two sides through a smooth nose at `r = 0`.
The chord fraction is `r * r`. A small gap separates the two trailing edges.
`t` runs from root to tip. The face uses `Back` so its leading-edge normal points
out of the section. The inspection script needs Python with FreeCAD and Part.

```sh
aetheris inspect fixtures/Canonical/EquationSurfaces/blade.firmament --json
aetheris build fixtures/Canonical/EquationSurfaces/blade.firmament --output artifacts/local/blade.step
python scripts/check-equation-blade.py artifacts/local/blade.step
```

The checker reads the STEP and compares it with an independent implementation
of the reference design. It measures paired section thickness at equal chord
fractions, the chord and angle from nose to mean trailing edge, the quarter-chord
stacking point and the oriented normal. Changing the design requires updating
that reference. Change `--budget-mm` when testing a different fit tolerance.

## Inspect highlights and joins

Run the review on the [blade](../../../fixtures/Canonical/EquationSurfaces/blade.firmament).
Add `--surface Airfoil.Skin` to select a specific law when there are several.
The sheet is drawn from the equation and its fitted spline in model coordinates.

```sh
aetheris surface-review fixtures/Canonical/EquationSurfaces/blade.firmament --svg artifacts/local/blade.svg --json
```

The first two views show a virtual striped environment reflected in the exact
and fitted normals from the same orthographic camera. The map plots angular
error in the reflected ray on a fixed 0–0.05° scale, with U increasing right
and V increasing upward. Dark blue means low error, orange the top of the scale.
The map includes both visible and hidden regions. The section comb compares
the two U curves at the V station of the largest sampled curvature error.
Whiskers point opposite the curvature vector. Both curves share a scale within
the sheet, scaled for readability in that section.

For the blade, try adding `maxCurvatureErrorPerMm: 0.0001` next to
`maxDeviation: 0.005mm` in a copy. Rebuild and review that copy. The optional
field takes a positive number in inverse millimetres. It applies only to
`Approximate`. It controls the sampled shape operator error and the jump across
each interior knot. The fitter also guards the starting fit's worst jump,
with a floor of 0.000001/mm on that additional guard. It may refuse even when
the position budget passes. In that case, narrow the domain or relax the
curvature target. Run the independent blade checker with
`--curvature-per-mm 0.0001` to check both quantities on the exported STEP.

To compare separate patches, select full edges with matching parameter
correspondence. The [two-chart example](../../../fixtures/Canonical/EquationSurfaces/joins.firmament)
uses different parameter speeds across the join.

```sh
aetheris surface-review fixtures/Canonical/EquationSurfaces/joins.firmament --surface Layout.Left --join U1 Layout.Right U0 --json
```

`U1` fixes normalized U at one. Use `U0`, `V0` or `V1` for the other edges.
`--reverse` reverses the partner's edge parameter. Normals follow the laws'
U × V order, independent of Panel orientation. The boundary comparison is in
the text or JSON report. The SVG always describes the selected surface.

Read each join in order. `BelowG0` indicates a gap over 1e-7 mm, `G0` a
normal change over 0.001°, and `G1` a curvature jump over 1e-6/mm. The last
status, `G2WithinSampledTolerance`, means all three checks passed at the
sampled locations. The curvature metric is the Frobenius norm of the difference
of the second fundamental forms in corresponding orthonormal tangent frames.
A successful review can contain failed joins. Check `review.joins` and the
optional `boundary` record for status and normalized witnesses. The review
supports regular polynomial patches of degree three or five on each axis. It does not locate matching
trimmed edges, bound unsampled curvature or certify Class A quality.

## Blend two surface edges

The [blade root](../../../fixtures/Canonical/EquationSurfaces/blade-root.firmament)
connects a planar platform to a twisted skin. Declare both supports first,
then pick the edge where the first ends and the second begins.

```firmament
Surface Root {
    blendG2: [Airfoil.Platform.V1, Airfoil.Skin.V0]
    startSpeed: 2.5
    endSpeed: 0.06
}
```

Use `blendG2` inside a Concept Struct in place of `from`, the parameter list
and domains. Both supports must be non-rational bicubics. Follow the same
direction along U on both rails. Normalized U pairs the stations, even if
the two domains or knot vectors differ. V increases through all three panels.
A blend spans [0, 1] in both directions. Query it with `Airfoil.Root.At(u,v)`
and include it in a sheet model with `Panel Transition { surface: Airfoil.Root;
orientation: Back }`. The blade uses `Back` consistently across all three
panels. Select each Panel orientation separately to suit the intended outside.

The speeds multiply each support's derivative with respect to **normalized V**.
For instance, a 120 mm span and `endSpeed: 0.06` give a 7.2 mm Z component
at the skin. Start near the gap length divided by the support's transverse
speed. The optional `startAcceleration` and `endAcceleration` let you redistribute
the bend without changing the boundary curvature. These four controls are
dimensionless. Speeds default to one and must be positive. Accelerations
default to zero. Give any control a pair such as `startSpeed: [2.2, 2.8]`
to vary it linearly from U0 to U1. This raises the blend degree along U
from three to five. Use a constant when a single value works across the
whole rail. If the strip folds, check the rail order and direction,
reduce the speeds and try zero acceleration.

```sh
aetheris surface-review fixtures/Canonical/EquationSurfaces/blade-root.firmament --surface Airfoil.Root --svg root.svg --json
aetheris surface-review fixtures/Canonical/EquationSurfaces/fender.firmament --surface Body.Shoulder --svg shoulder.svg --json
```

The first image includes both adjoining surfaces. The second unwraps their
reflections and marks the two joins with green ticks. The third maps absolute
normal curvature along V over the transition alone. The comb crosses both
joins at midspan. Inspect `review.blend.startJoin` and `review.blend.endJoin`
separately from `review.joins`, which measures the knots inside the patch.

The transition follows the **realized splines**. Its reported position error
compares the spline to the construction from those rails. Errors in the
original support fit and deviations from a separate target shape need their
own checks. The [fender](../../../fixtures/Canonical/EquationSurfaces/fender.firmament)
shows how to fit the controls to a design field. Export gives three open
sheets with matching boundaries. The sampled fold check cannot exclude every
self-intersection. Arbitrary trims, corners and sewing are outside this operation.

## Fill a four-sided opening

Use `junctionG2` when the curves and slopes on all four sides are already
part of the design. The [front corner](../../../fixtures/Canonical/EquationSurfaces/coupe-junction.firmament)
joins the street coupe's nose, shoulder, flank and hood. Here is the
unguided version of its centre surface inside `Concept Struct Body`.

```firmament
Surface Corner {
    on: XZ
    junctionG2: [Body.Nose.U1, Body.Shoulder.U0, Body.Flank.V1, Body.Hood.V0]
}
```

Name four earlier surfaces in order of increasing U, then increasing V.
The first contributes its high U edge, the second its low U edge, and
the other pair contributes the high and low V edges. Use clamped cubic
graphs with simple uniform interior knots over XY, XZ or YZ. Their full
edges must bound a rectangle in the projection plane. Opposite sides
must have the same number of controls along the boundary, from 7 to 24.
Supports can have different widths and depths.

The solver fixes three rows against each neighbor. If two sides demand
different heights, slopes or second derivatives at a corner, adjust those
supports together. Loosening the guide tolerance cannot fix them.

To steer the interior, add both `guideHeights` and `maxGuideError`. For
example, `guideHeights: [[811.735mm]]` and `maxGuideError: 0.04mm` ask
for a Y height at the centre of this XZ patch. A grid of M rows by N
columns gives heights at normalized U = i/(M+1) and V = j/(N+1), counting
from 1. Use up to 32 rows and 32 columns. These points guide the surface
between its edges. Their tolerance applies only at those stations.

Give the four neighboring panels and the fill the same `stitch` name and
orientation for a single open sheet. You can include surrounding corner
panels when their whole boundaries meet with sampled G2 continuity.
For a cut across this network, use the same projected outline and retained
side on the panels crossed by the cut, as described below.

```sh
aetheris surface-review fixtures/Canonical/EquationSurfaces/coupe-junction.firmament --surface Body.Corner --json
aetheris build fixtures/Canonical/EquationSurfaces/coupe-junction.firmament --output corner.step
```

Read `review.junction` for the accepted candidate, refused alternatives,
guide errors, fairness scores and four measured joins. The general spline
residual compares the representation to the constructed patch. To check
fidelity to an original scan or equation, compare at separate points that
were withheld from the fit.

## Repair a polygonal opening

If you have a continuous surrounding skin, use `fillG2` with a closed
polygonal `Outline2`. The [street coupe example](../../../fixtures/Canonical/EquationSurfaces/coupe-opening.firmament)
rebuilds the nose through a six-sided rim. Its `Body` struct contains
the original `Surface Skin` and `Outline2 Rim` followed by this declaration
with optional guide stations.

```firmament
Surface Repair {
    fillG2: Body.Skin
    opening: Body.Rim
    guideStations: [[466mm, 662mm, 812.057mm]]
    maxGuideError: 0.04mm
}
```

Use `Panel Front { surface: Body.Repair; orientation: Back }` to export
the surrounding frame and all the repair faces as a single open sheet.
The compiler creates the cut and selects a layout. Omit `projectTrim`,
`stitch` and `form` on this panel. Inspect the actual sector outlines,
extraordinary vertices, candidate scores and seam errors in `review.opening`.

```sh
aetheris surface-review fixtures/Canonical/EquationSurfaces/coupe-opening.firmament --surface Body.Repair --json
aetheris build fixtures/Canonical/EquationSurfaces/coupe-opening.firmament --output corner.step
```

- The skin must be a single cubic height graph with simple uniform
  internal knots. The outline selects the projection plane. Place 3–64
  straight sides entirely inside the skin. Concave outlines are allowed.
  Avoid self-intersections, repeated points, tiny edges and sliver sectors.
- Each optional station is a triple of lengths in **plane order, then height**.
  For XZ that means X, Z, Y. Supply up to 256 interior stations with a
  positive `maxGuideError`, or omit both fields for an unguided fair fill.
- The solver replaces only coefficients whose entire four-span influence
  fits in the opening. Controls that reach the surrounding skin stay fixed,
  even when the control point lies inside the outline. Use a finer skin
  if the locked band leaves too little freedom to meet the guides.
- The compiler can halve the knot spacing until a control becomes free.
  Limits are 48 spans per axis and 1–1024 free controls. A narrow cut can
  exhaust that budget. Crop the parent domain more tightly or move the rim.
- All sectors are trimmed cubic restrictions of one recovered graph.
  Their shared topology can have any number of patches around a vertex
  within the layout budget. This route requires a common projection and a
  surviving parent surface. Use `junctionG2` for four separate supports.

## Cut a wheel opening

The [wheel arch](../../../fixtures/Canonical/EquationSurfaces/wheel-arch.firmament)
keeps the wheel centre and radius in a side-view `Curve2`. The panel owns the
cut. To allow another 4 mm of radial clearance, edit only the panel.

```firmament
Panel Fender {
    surface: Body.Flank
    projectTrim: Body.Opening
    trimOffset: 4mm
    orientation: Back
}
```

```sh
aetheris surface-review fixtures/Canonical/EquationSurfaces/wheel-arch.firmament --panel Fender --svg arch.svg --json
aetheris build fixtures/Canonical/EquationSurfaces/wheel-arch.firmament --output arch.step
```

- An exact circle or axis-aligned ellipse on `XY`, `XZ` or `YZ` removes
  its interior. Keep it inside the sheet for a hole, or cross one side
  twice for an opening. Move it away from tangencies or corners.
  A circular `trimOffset` changes the radius in the sketch plane and defaults
  to zero. It does not measure clearance along the curved skin.
- The surface must project to the sketch plane with increasing affine U and V.
  This gives each point a unique depth. An equation surface can supply that
  graph. For fitted data, use `on`, `rangeU`, `rangeV` and `heightPoles` as
  in the example. The ranges are lengths along the plane axes. Each row
  corresponds to one U pole, with V varying across the row. Enter 4–128
  poles per direction for a uniform clamped bicubic spline. Heights are
  control coordinates along the remaining world axis (Y for XZ), in length
  units. Surface evaluation still uses normalized parameters.
- The panel retains the source curve reference. The split side of the
  example becomes `SouthStart`, `Trim` and `SouthEnd`. The STEP sheet carries
  a spatial edge and its parameter-space curve on the support.
- Read `trim` in the review JSON for sampled projection and lift errors.
  The support review alone cannot say how closely a fitted net reproduces
  the original measurements. Check those independently.

## Project a closed outline across panels

Use the same named sketch for the [door](../../../fixtures/Canonical/EquationSurfaces/coupe-door.firmament)
and the [opening](../../../fixtures/Canonical/EquationSurfaces/coupe-frame.firmament).
The door keeps the inside across two supports. The opening keeps the outside
on a single support, so the cut becomes an inner wire. The
[side glass](../../../fixtures/Canonical/EquationSurfaces/coupe-glazing.firmament)
uses the same method on the cabin.

```firmament
Model Insert {
    units: mm
    Concept Struct Body {
        Outline2 Perimeter {
            on: XY
            vertices: [[10mm,10mm], [90mm,20mm], [85mm,55mm], [15mm,50mm]]
        }
        Surface Left {
            parameters: [u,v]
            domainU: [0,1]
            domainV: [0,1]
            from: Point3(50mm*u, 60mm*v, 10mm*u*v)
        }
        Surface Right {
            parameters: [u,v]
            domainU: [0,1]
            domainV: [0,1]
            from: Point3(50mm+50mm*u, 60mm*v, 10mm*v+10mm*u*v)
        }
    }
    Panel A { surface: Body.Left; projectTrim: Body.Perimeter; retain: Inside; stitch: Pair }
    Panel B { surface: Body.Right; projectTrim: Body.Perimeter; retain: Inside; stitch: Pair }
}
```

By default `Outline2` connects 3–4096 length pairs with straight segments and closes
automatically. Use either winding. Omit the repeated final point. For a
smooth design law, supply a closed `Curve2` with `representation: Approximate`
and an explicit `maxDeviation`. The panel follows its bounded polyline.
That sketch error is separate from the reported edge-to-surface error.

`retain` selects `Inside` or `Outside` (default) for a polyline. Each support
must meet the outline and leave one connected region. Concave contours work.
Use one simple outline per panel. Separate self-intersections, remove short or
backtracking edges and shift seams away from vertices, tangencies and corners.
The projection must be an increasing affine graph as for the wheel opening.

Give adjacent panels the same `stitch` name to export one open shell. Match
orientation, sketch, retained side and the entire common edge. The shared edge
has a different parameter-space trace on each face. The compiler checks
position along that edge. Check tangent and curvature continuity separately.
Omit `stitch` to keep sheets independent.

```sh
aetheris build fixtures/Canonical/EquationSurfaces/coupe-glazing.firmament --output glazing.step
aetheris surface-review fixtures/Canonical/EquationSurfaces/coupe-glazing.firmament --panel ForwardGlazing --svg glass.svg --json
```

## Set a door gap or recess a pane

The [door and surround](../../../fixtures/Canonical/EquationSurfaces/coupe-shutline.firmament)
share one `Outline2` with `interpolation: PeriodicCubic` and `gap: 4.2mm`.
The stations define the centre of the gap. Use `retain: Inside` for the
insert and `retain: Outside` for the opening. Each rim moves 2.1 mm from
that centre along the normal **in the sketch plane**. Reversing the station
order preserves the retained side. The measured distance across a steeply
sloped 3D surface can be substantially larger.

### Choose what the gap measures

For a door that needs 4.2 mm of physical clearance even at a steep turn,
keep the same stations and add two fields to `Body.Perimeter` in the
[door example](../../../fixtures/Canonical/EquationSurfaces/coupe-shutline.firmament).

```firmament
gap: 4.2mm
gapMode: PhysicalClearance
gapOn: Body.Skin
```

| `gapMode` | What the number means | How the rims move |
| --- | --- | --- |
| `Projected` (default) | Width in the drawing plane | Half each way in the sketch. Omit `gapOn`. |
| `PhysicalClearance` | Straight-line distance between facing edges in space | The insert moves half the width along the skin. The opening adjusts to meet the specified clearance. |
| `SurfaceDistance` | Length along the skin across the gap | Each rim moves half the width on a geodesic perpendicular to the centre curve. |

Use `PhysicalClearance` to check whether edges come too close together.
Use `SurfaceDistance` for a stripe or groove measured with a flexible tape.
On a curved skin, the tape spans a longer path than a straight gauge.

Both measured modes need `PeriodicCubic`, a positive length and one named
C2 graph surface covering the whole cut and both rims. `gapOn` can refer
to a later member. Use the full master even when the door panels occupy
separate subpatches. Their trimmed edges must agree with that master to
0.00001 mm at the checked points. A partial skin, fold, cusp or incompatible
panel stops the build. Extend the master, reduce the width, or soften a
tight corner. Use projected mode if the insert also needs a recess.

In `surface-review --json`, `trim.maximumGapFitErrorMm` measures the sampled
position error per fitted rim against its construction target. It is separate
from the nearest distance between the two edges. Physical clearance also
checks sampled distances in both directions within 0.0005 mm. These checks
apply to the cut on the common skin. They do not cover edge returns,
glass seals, part motion or manufacturing variation.

### Recess a pane

The [side glass](../../../fixtures/Canonical/EquationSurfaces/coupe-pane.firmament)
uses the same spline option with no gap. Its panels share a recess.

```firmament
Panel ForwardGlazing {
    surface: Body.Forward
    projectTrim: Body.Perimeter
    retain: Inside
    recess: 3.5mm
    stitch: Glazing
    orientation: Back
}
```

- Supply 4–256 length pairs, with no repeated last station. The periodic
  cubic interpolates the stations using cumulative chord length. The centre
  curve is C2. The realized trim fits coupled, tangent-continuous spline
  curves in space and UV. `gap` defaults to zero in projected mode. Choose a smaller
  non-negative gap or soften corners if an offset pinches or crosses itself.
- `recess` moves the retained insert inward, opposite its oriented normal.
  Use the same depth on both sides of a stitch. The compiler projects onto
  the original surface, then transfers the parameter-space cut to the recessed
  surface. The projected gap applies **before** recession. Recess does not
  construct walls, a lip or a thickened solid.
- A recess needs a regular bicubic graph with simple internal knots. Refine
  the master or reduce the depth if a sampled fold occurs or the largest
  sampled normal-offset vector residual exceeds 0.01 mm. This check covers
  the retained region and its edges. It cannot certify global injectivity.
- Run `surface-review --panel ForwardGlazing --json` with the example file.
  `trim` reports the gap, recess, residual and edge errors. The certificate
  and whole-surface review describe the master. The trimmed preview shows
  the realized pane. Preserve surface curves (pcurves) during STEP exchange
  to keep each edge's parameterization on its face.

## Close an insert into a solid

Use `form: Solid` to give a trimmed panel an inside face and close its
perimeter. The authored face remains the exterior. Thickness grows inward,
opposite the oriented normal. Add `returnDepth` to turn the free edge
inward. The return is sharp unless you specify an inside `bendRadius`.

```firmament
Model Cover {
    units: mm
    Concept Struct Layout {
        Outline2 Edge {
            on: XY
            interpolation: PeriodicCubic
            vertices: [[75mm,50mm],[50mm,75mm],[25mm,50mm],[50mm,25mm]]
        }
        Surface Skin {
            parameters: [u,v]
            domainU: [0,1]
            domainV: [0,1]
            from: Point3(100mm*u,100mm*v,0mm)
        }
    }
    Panel Cap {
        surface: Layout.Skin
        projectTrim: Layout.Edge
        retain: Inside
        form: Solid
        thickness: 1mm
        returnDepth: 5mm
    }
}
```

- `thickness` alone remains descriptive metadata on an open sheet. A solid
  requires a positive thickness. Omit `returnDepth` for simple thickening.
  A recess and simple thickening can coexist, for example on a glass pane.
- Measure `returnDepth` from the outer skin, including the gauge. It must
  exceed the thickness. A return requires a flush insert. If the outline has
  a gap, choose `PhysicalClearance` or `SurfaceDistance` and set `gapOn`.
- Export one complete insert per model. To use the
  [door](../../../fixtures/Canonical/EquationSurfaces/coupe-shutline.firmament),
  keep the Concept surfaces, remove `Panel Surround`, set `gapMode: PhysicalClearance` and `gapOn: Body.Skin` on the perimeter, and set
  `form: Solid`, `thickness: 0.8mm` and `returnDepth: 6mm` on **both**
  door panels. Their seam stays internal to the skins. Keep the material,
  orientation, outline, gauge, depth and stitch name consistent.
- Use a closed `PeriodicCubic` insert on regular bicubic graphs with simple
  internal knots. A stitched return needs a common gap reference. Reduce
  the gauge or depth if a wall folds or the inset changes seam crossings.
  The back face must pass the sampled 0.01 mm normal-offset fit check.
  Check the resulting STEP independently for self-intersections and fit.
  A valid solid does not establish bend allowance, minimum bend radius,
  forming feasibility or a flat pattern.

### Round the return or fold an open hem

For a rounded 90° return, add `bendRadius: 1mm` to `Panel Cap` above.
The outside radius is the inside radius plus the thickness. The depth
must exceed that outside radius. The compiler moves the skin contact
line inboard to make room for the round.

For a 180° open hem, replace the panel in that example with this one.

```firmament
Panel Cap {
    surface: Layout.Skin
    projectTrim: Layout.Edge
    retain: Inside
    form: Solid
    thickness: 1mm
    returnDepth: 4mm
    bendRadius: 1mm
    hemLength: 4mm
}
```

- `hemLength` measures the straight folded leg from its tangent point to
  its free edge. At tight corners the leg can run obliquely. Measure the
  perpendicular overlap separately if the hem captures a second part.
- Set `returnDepth` to twice the outside radius for a continuous U bend.
  A greater depth leaves a straight section between two quarter bends.
  The example has a nominal 2 mm clear opening between the flat faces.
- For a gapped outline choose `gapMode: PhysicalClearance` and a common
  `gapOn` skin. The gap is measured from the opening to the outside of
  the bend. The original unbent cut line is no longer the trim edge.
  Keep the same bend and hem values on each member of a stitch group.
- These are polynomial approximations of circular sections. The compiler
  checks local reversals and samples clearance to the inner skin. Check
  the exported part for nonlocal contact. This construction does not
  model a crushed hem, bend relief, a captured inner panel or forming strain.

## Fields and limits

- Declare up to 192 named surfaces in plain, unplaced Concept Structs. For equation
  surfaces the frame is `World` in definition coordinates. Specify `on: World` or omit it.
- `parameters` gives two distinct local Float names in U, V order. `domainU`
  and `domainV` are finite increasing dimensionless pairs.
- `from` returns a Point3 with three Length coordinates. Ordinary typed Functions,
  nested calls and Records are inlined. The surface expression subset admits
  arithmetic, integer `Pow` from −32 to 32, `Sin` and `Cos`. Use radians for
  dimensionless angles or explicit degree/radian quantities. A manufacturing
  tolerance cannot silently disappear into a nominal coordinate.
- `Exact` is the default. The compiler checks polynomial structure up to degree
  three in each parameter, including mixed terms. It constructs a cubic Bézier
  net from corner positions and derivatives. Unsupported exact laws are refused.
- `Approximate` requires a positive `maxDeviation` length. A polynomial with an
  exact lowering can still use it. Otherwise the compiler bounds the position
  error of bicubic Hermite interpolation using fourth derivatives and their
  transverse derivatives. It splits individual knot spans up to 64 per direction
  and refuses if the bound exceeds the budget or a denominator can approach
  zero. Try a smaller domain. Interior double knots preserve first derivatives.
  Curvature can jump across them.
- `interpolationErrorBound` covers interpolation in the mathematical model,
  excluding floating-point roundoff. `maximumSampledPositionResidual` is the
  largest observed position error in mm. Its witness uses normalized U and V.
  `maximumNormalDeviationDegrees` is sampled within spans. It does not constrain
  seam continuity or promise smooth shading. Singular inspection samples block
  a Concept surface. These checks do not establish global injectivity or a
  watertight solid.

See [equation curves](equation-curves.md) for the one-parameter form and
[section chains](section-chains.md) for construction from successive profiles.

## Editing a surveyed surface

[Claude mobile](../../../fixtures/Canonical/EquationSurfaces/claude-mobile.firmament)
is a standalone editable coupe. Build it directly from source.

```sh
aetheris build fixtures/Canonical/EquationSurfaces/claude-mobile.firmament --output coupe.step
```

Change `roofLift` to `25mm` in `Design` to raise the centre of the roof.
`CrownWeight` distributes that change over the survey. Change `wheelbase`
to `2500mm` to stretch the body and move both axles. The nose is the X
origin, so the overhangs also stretch. Tyre diameters and widths stay
fixed. Front and rear tracks are independent. Check wheel clearance and
trim fit again after changing proportions. The sheet compiler does not
solve assembly contacts.

The inputs to a station surface are **samples** at the intersections of a rectangular grid.
A natural cubic interpolates them in both directions. There are two
ways to specify the stations.

- `stationRows` is a rectangular list of rows of `[x,y,z]` lengths.
  Use it for spatial sections, such as the tyre profile at successive angles.
- `depthRows` stores just Z. Each row steps along `rangeU` and each
  entry steps along `rangeV`. Those ranges are XY lengths on the Z=0
  plane relative to the XY position of `eye`. The ray from the eye
  through that point meets the given Z at the station. The eye must
  have negative Z and all stations must be above it. `symmetry: MirrorV`
  reflects the survey about the eye's XZ plane. Start V at zero and
  supply the central station only once.

### Station spacing

By default the rows and columns are evenly spaced. Set `stationsU`
and `stationsV` independently to concentrate samples near a tight turn.
Each list contains dimensionless parameters, one per input row for U
or one per input column for V. Start at 0, end at 1 and increase by
at least 0.00000001 at each step. With `MirrorV`, `stationsV` specifies
the supplied half. For example `[0,0.4,1]` becomes `[0,0.3,0.5,0.7,1]`
on the full surface. The centre remains at 0.5. `lift` uses the resulting
full-surface parameters. Nonuniform intervals change where the samples
are, so resample the design when you change them.

The coupe uses shorter spans near the wheel arches and light bar.
Its patch edges share control points in one cubic surface with two
continuous derivatives across simple interior knots. The inlay outlines
are independent of this grid. The example's survey script chooses the
spacing before writing the model. Firmament keeps that layout fixed
when you edit the design.

Use 3–512 stations on each axis, up to 131072 points after reflection.
Optional `scale` and `offset` act componentwise in that order. Optional
`lift` is a length expression evaluated at each transformed station
and added along world Z. Its `u` and `v` range from zero to one across
the full grid. The interpolant defines the surface. Input samples
alone cannot establish a tolerance against the original object.
Coincident rows can give singular stations. Check between stations for
folds and reflection drift, especially around tight blends.

On a `depthRows` surface use `chartBoundary` to retain one closed linear
XY `Outline2` in the original eye-relative chart. Curved spatial edges
follow the spline between the chart vertices. `inlays` takes other such
outlines strictly within that boundary. They must be separate, with no
touching, crossing or nesting. Use at most 63 inserts and 4096 total
vertices. This partitions the STEP sheet into flush faces sharing the
same support and edge curves. These regions follow the surface when
you change its proportions. They do not cut a physical gap, recess the
glass or add material. Use separate panels for those operations. Omit
`form` and `stitch` on this partitioned sheet.
