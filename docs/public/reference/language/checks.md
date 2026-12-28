# Checks and measurement

For `schema CNC`, [Assert Manufacturing](../../firmament/cnc.md#assert-manufacturing-requirements) checks the selected job and reports per-feature feed time, proof and counterexamples.

## What `validate` and `build` check

`validate` runs the full engineering compilation in memory and writes nothing. A
valid result means the part would build. `build` does the same and writes the
artifact. Both evaluate requirements and assertions.

- `--parse-only` stops after static admission and reports `ParsedNotBuilt`. That
  proves the source parses and binds, not that it builds. Domains without a
  static path reject the option as `NotValidated` instead of quietly running a
  full build.
- `--explain` adds developer detail: which front end admitted the file, lexical
  scopes, bound arguments.
- `--json` gives a machine-readable report. See [diagnostics](../diagnostics.md).

Two domains differ:

- **Analysis.** `validate` binds geometry, material, selections and settings and
  reports `BoundNotSolved`; binding does not promise the solver converges.
  `build` (or the dedicated `fea --out-dir`) solves and writes the analysis
  artifacts to the output directory.
- **Drawings.** `validate` and `build` dispatch to the drawing compiler, which
  writes a drawing artifact directory; `drawing compile --out-dir` is the
  dedicated command. [Automatic drawing generation](../../drawings.md) needs a
  supported dimension plan; `--reference-only` explicitly asks for an incomplete
  visualization.

Asking an analysis or drawing build for a `.step` output rejects. Export the
geometry from its own source.

## Assertions

Assertions are available in mechanical parts built from primitives, extruded
Profiles and Compose. Other domains, including Revolve, reject them rather than
accepting the block and ignoring it.

Assertions check the final exported engineering body. They do not alter geometry,
add PMI, or specify a manufacturing tolerance. Normal `validate` and `build` both
enforce them. A failed assertion or an assertion that cannot be verified rejects
the build; it is never a successful build with a hidden `passed: false` result.

### Check a named through-hole

Run `aetheris measure part.firmament --json` and look under `holes`. Copy the corresponding
`Assert.Near Hole` from `assertionTemplates` into the model and check its expected
values against your design. A template checks the support-local center, the diameter
and any counterbore or countersink. A through hole's depth, entry and exit follow the
stock and its placement, so a template leaves them out. Add them from `holes` when they
are part of the design. The suggested 0.001 mm tolerance is for regression
checks. Use a unique name, including a generated pattern member such as `mounts_Right`. For a complete
example see [the checked mounting plate](../../../../fixtures/Regression/Assertions/named-holes.firmament).

```firmament
Assert.Near Hole mounts_Right {
    entry: [18mm, 0mm, 10mm]
    diameter: 6mm
    counterboreDepth: 4mm
    tolerance: 0.001mm
}
```

Supply at least one measurement and a positive tolerance in mm. Each coordinate
is checked independently. `center` is the evaluated Point2 in the support frame.
`entry` and `exit` are world coordinates of the circular rims on the final solid.
`diameter` is the shaft diameter. `depth` runs from entry to exit, including any
recess. Use `counterboreDiameter` and `counterboreDepth` for a flat recess, or
`countersinkDiameter` and `countersinkDepth` for a cone ending at the shaft.
A missing name, ambiguous target, missing recess or unverified pair of rims
rejects the check. Blind holes and anonymous imported faces are outside this check.

A hole check can follow a design parameter. For an upright with local X running
across the extrusion, use `center: Point2(width / 2, 35mm)` inside
`Assert.Near Hole`. Widening a 20 mm extrusion to 26 mm changes the expected
X coordinate from 10 to 13 mm. A hole left at 10 mm then fails the build.
A fixed interface can instead use a literal expected point. The tolerance is
a numerical verification threshold, independent of manufacturing PMI.

### Check a body

Use `Assert.Near Volume` and `Assert.Near Bounds` for comparisons with an
explicit positive tolerance. Volume uses `mm^3` and bounds use `mm`. Pick the
tolerance from the design's verification needs. The compiler uses the same
final-body measurements and rejects missing, zero or wrongly dimensioned
tolerances. Topology counts remain exact.

**Complete file with volume, bounds and topology checks:**

```firmament
Model CheckedBox {
    units: mm
    Box Body { size: [10mm, 8mm, 6mm] }
    Assert.Near Volume Body { expected: 480mm^3; tolerance: 0.001mm^3 }
    Assert.Near Bounds Body {
        min: [-5mm, -4mm, 0mm]
        max: [5mm, 4mm, 6mm]
        tolerance: 0.001mm
    }
    Assert Topology Body { faces: 6; edges: 12; vertices: 8; shells: 1 }
}
```

`Assert Volume` accepts finite nonnegative `expected` and `tolerance` literals in
`mm^3`, plus an optional string `note`. Exact BRep methods take precedence: a few
closed-form recognizers, then the boundary integral, which applies to any closed body
whose faces are planes, cylinders, cones, spheres, tori, ellipsoids, linear extrusions
or B-spline surfaces and whose every edge has a trim curve on its faces. It integrates
the divergence theorem over the exact surfaces and trims, with no mesh, and reports an
error bound from its quadrature and from how closely each trim curve follows its edge.
Otherwise, a compiler-retained analytic SDF qualified against the exported primitive supplies an adaptive occupied
volume interval. The entire interval must lie inside `expected ± tolerance` to
pass. A disjoint interval fails; an overlapping but inconclusive interval rejects
as **unverified**, including when the deterministic subdivision budget runs out.
The midpoint is an estimate, not an exact volume. Display-mesh mass estimates do
not gate an assertion. A part without an exact method or complete
SDF reports that limitation instead of silently accepting its volume assertion.
The SDF assertion route covers qualified single Box, Cylinder, Cone, Sphere and
Torus primitives, plus complete final-boundary recognition of axis-aligned
rectangular stock with separated circular Z-through holes. This latter path works
for native parts and imported STEP with the same admitted boundary. It requires
one qualified closed material shell and accounts for every face, loop and edge;
an additional unrecognized feature rejects the entire field lowering. A display-only
or legacy Boolean mirror is insufficient evidence that the field matches exported
material, and is not promoted to volume authority.

`Assert Bounds` compares exact world-space minima/maxima, using the optional
nonnegative length `tolerance` (default 0mm). Exact bounds currently cover qualified
rectangular plate/box stock with Z-through holes and planar straight-edge bodies.
It rejects other families rather than treating sampled points or a Boolean field's
conservative enclosing box as the actual extrema. `Assert Topology` checks one or
more nonnegative integer `faces`, `edges`, `vertices`, `shells` counts in the exported
BRep. Counts describe kernel topology, so use them deliberately when topology itself
is the regression contract. All three families accept `note`. Historical PascalCase
field aliases remain accepted; new source uses camelCase.

The target must name the uniquely identified exported product. Requesting an earlier
body in a multi-body program does not measure the last body under the earlier name.
## Tolerance stack-ups

In a Model, name the published PMI dimensions in a signed chain. The
[bearing mount](../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)
checks the remaining material beneath its pockets and counterbores.

```firmament
Assert ToleranceStackup PocketFloor {
    chain: BlockThickness - PocketDepth
    require: clearance >= 7.5mm
}
```

The thinnest stock is 13.9 mm and the deepest pocket is 6.1 mm, giving
a minimum floor of 7.8 mm. Subtracting an asymmetric interval swaps its
upper and lower deviations. A repeated requirement such as two pocket
depths contributes once per checked instance. Its quantity is not a multiplier.

Use at least two distinct dimension names joined by `+` or `-`. Generated
callout components such as `MountSize.CounterboreDepth` are valid names.
Missing, basic, duplicate and untoleranced terms reject the assertion.
Select [general tolerances](../../firmament/pmi.md#general-tolerances) or
set individual limits. The author is responsible for the physical relation
between terms. The compiler checks the stated arithmetic and minimum in mm.
It does not infer alignment, GD&T effects or statistical independence.
Successful builds and validation expose `toleranceStackups` with the interval,
required minimum and signed contributions. `measure` skips assertions.

Assembly `Assert ToleranceStackup` checks the worst-case minimum along a unique
dimensional relation path:

```firmament
// Inside an Assembly with these semantic endpoints and dimensional relations:
Assert ToleranceStackup AxialReach {
    between: [BearingModule.FixedSupport.Housing.Datum, BearingModule.Rotor.Shaft.Shoulder]
    require: clearance >= 44.90mm
}
```

The assembly compiler sums nominal values and asymmetric tolerance intervals,
reversing their signs when traversing a relation backwards. Unresolved endpoints,
missing or ambiguous paths, and a minimum below the requirement reject compilation.
This checks declared dimensional relations; it does not infer a tolerance chain
from spatial proximity, perform statistical RSS analysis, or create PMI. Use typed
dimensions and explicit PMI for manufacturing requirements. `Between`, `Require`
and `Clearance` remain compatibility aliases. Unknown or duplicate fields fail.
See [assembly authoring](../../firmament/assembly-authoring-foundation.md).

## Clearance and interference between placed parts

Inside an Assembly or Subassembly, use `Assert OpenCascade` to check the nominal
solids in their solved positions. For example, a pin may fit inside the bore
and still leave too little clearance.

```firmament
Assert OpenCascade RunningFit {
    between: [Fit.Plate, Fit.Pin]
    require: clearance >= 0.05mm
    tolerance: 0.000001mm
}
Assert OpenCascade NoClash {
    between: [Fit.Plate, Fit.Pin]
    require: noInterference
}
```

- Name two distinct solid Part occurrences. Use paths relative to the containing
  assembly or prefix them with its tree root. Each instance of a reusable
  Subassembly checks its own pair.
- `noInterference` allows contact. Any positive measured common volume fails
  both forms, including full containment. `clearance` is the shortest distance
  in mm. For a concentric shaft and bore the gap is radial.
- The optional numerical allowance defaults to zero. The measured gap plus
  this allowance must reach the required minimum. Use a nonnegative length
  smaller than the positive minimum. Only zero is allowed for contact checks.
  Use `Assert ToleranceStackup` separately for manufacturing variation.
- A missing worker, invalid STEP transfer, unmeasurable pair or unresolved
  occurrence blocks the build. A successful parse alone never qualifies a fit.
  The existing assembly overlap and contact checks still run.

See [the supplier revision example](../cad-interop.md#check-a-supplier-revision)
for the complete project, CLI results and C# host setup.

### Clearance through a motion

Add `during` to check the full duration of a named Motion. Omit it to check
the current pose. Both `clearance` and `noInterference` accept this field.

```firmament
Assert OpenCascade RunningFit {
    between: [Indexer.Wheel, Indexer.Stop]
    during: Turn
    require: clearance >= 0.05mm
}
```

The [roller example](../../../../fixtures/Regression/Assertions/supplier-sweep.firmasm)
uses the same `pin.step` as the supplier revision example. The roller follows
a 20 mm radius orbit past a stop 24 mm from the pivot. A 1 mm roller radius
and 2.9 mm stop radius leave 0.10 mm at closest approach. Increasing the
stop radius to 3.01 mm creates a clash even though both endpoints are clear.
Run `python tools/Aetheris.Connectors/verify_exchange.py verify-sweep` with
the Release CLI built and FreeCAD available to replay all three sizes.

The solver splits at keyframes and bounds relative movement between poses.
It subdivides intervals where the measured gap cannot establish clearance.
In JSON, `sweep.witnessSeconds` identifies an evaluated pose. A failure shows
one violation, which may occur after first impact. A pass provides a lower
bound over the clip in `clearanceLowerBoundMm`. The measured witness gap is
an upper bound on the minimum.

Use rigid revolute or prismatic joints with continuous, time-driven Linear
or Cosine tracks. A loop is checked for one complete cycle. Closure-driven
mechanisms, deforming spring operands, Hold, periodic or expression-driven
tracks and missing rotational bounds give an unresolved result. The build
also stops if 512 poses cannot settle the check, as can happen near grazing
contact. Split the motion or increase the clearance in the reported interval.

## Measuring

To discover measured values, including while fixing a failed assertion:

```sh
aetheris measure checked-box.firmament --json
aetheris measure sphere.firmament --sdf --error 50 --compare-mesh --json
```

`measure` admits and builds the geometry but explicitly reports `MeasuredNotAsserted`
and `assertionsEvaluated: false`. It prints measurement methods, volume interval and
uncertainty, exact bounds where available, topology counts, and copyable assertion
templates. `--error` is a requested absolute volume error in mm³, subject to the
bounded work budget (at most 1,000,001 field regions and 30 subdivision levels).
`budgetExhausted` discloses when the requested error could not be reached; the
reported interval remains usable at its actual uncertainty. Suggested tolerances cover numerical uncertainty; select the
design's acceptance range independently. `--compare-mesh` exposes the older mass
estimate for diagnosis, never as a substitute assertion authority.

The default engineering volume path prefers exact BRep methods (the closed-form
recognizers, then the boundary integral), then bounded SDF integration when the
compiler retains a field qualified to represent the **final exported body**. `--sdf`
requests that field path explicitly. A field for stock before holes or edits is
insufficient. Complete rectangular-stock/through-hole recognition derives its field
from the final exported BRep, independently of feature history. A body the boundary
integral cannot read (a surface kind without an evaluator, an edge without a trim
curve on one of its faces, or, on a sphere or torus, loops that do not run round
their faces' normals) and that has no qualified complete field reports volume
unavailable; display meshes and sampled point-cloud fields do not silently become
volume authority. The field recognizer does not admit slots, blind holes,
counterbores, countersinks, side holes, ribs, blends or arbitrary rotated stock.

For SDF measurements, `fieldQualification` names the evidence family,
`fieldCoveredFaceCount` reports covered final faces, and `fieldSourceStepSha256`
identifies the exact UTF-8 final STEP artifact used by the query. This is an artifact
receipt, including its metadata, rather than a geometry-only identity. Qualification
never comes from merely having a retained display field.

The integrator bounds partially occupied cells using analytic local field envelopes
and plane/box volume integrals. Curvature contributes to the uncertainty; it is not
estimated from a few sample points. Cells crossing unresolved CSG branches, primitive
singularities or unsupported envelope branches retain conservative whole-cell bounds
and subdivide. Thin features cannot disappear merely because their cell corners are
outside. JSON `affineCutRegions` and `intervalFallbackRegions` count visited cells
using each approach, including parents subsequently refined.

These numerical bounds depend on the supported field interval/envelope contract and
finite enclosing bounds. They include floating-point guards, rather than formally
outward-rounded interval arithmetic. They bound occupied volume, not surface-distance
error or manufacturing tolerance.
Cones below the scalar evaluator's supported local generator scale reject bounded
measurement with `sdf-volume-cone-scale-unsupported`; rescale the analytic definition.

SDF integration may be substantially more expensive and less precise than an
available exact formula. Use the returned interval and `budgetExhausted`, rather
than treating the midpoint as an exact value. Mesh export integrity remains a
separate check: a correct field volume does not prove that an STL is closed or
consistently wound.

For assembly values use `aetheris asm inspect assembly.firmament --json`; its
`assemblyIr.toleranceStackups` contains nominal/minimum/maximum, requirement,
pass/fail, and the signed contributor chain. Unlike `measure`, assembly inspection
evaluates declared stackup assertions and returns failure when one fails.
