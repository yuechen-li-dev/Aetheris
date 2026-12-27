# Geometry and semantic features

For exact regular solids, ellipsoids and the bounded whole-stock fillet, see
[regular polyhedra and ellipsoids in the syntax guide](../reference/language/solids-and-features.md#primitives).
`target: AllEdges` rounds every edge of untouched Box and regular Polyhedron
stock, and of other bodies whose faces are planes, cylinders and cones:
extruded polygons and line-and-arc profiles, cylinders, frustums, revolved
stepped parts, blocks with through, blind and counterbored holes. Convex edges
are rounded off and concave edges filled in, including where flat and curved
walls meet tangentially and where a concave edge meets convex ones (the inner
corner of an L). The body is built without the finish and then rounded whole.
Spline and elliptical edges, corners where two concave edges meet a convex one,
faces split in two along a plane, and corners where more than three edges meet
on a curved body are refused at the finish with what was found.

Ellipsoid BRep export uses exact rational quadratic patches and reimports them as
native exact quadrics. STEP also defines an [`ELLIPSOID` CSG primitive](https://www.steptools.com/docs/stp_aim/html/t_ellipsoid.html);
that entity is outside the [BRep face-surface select](https://www.steptools.com/docs/stp_aim/html/t_advanced_face_geometry_select.html).
The exporter retains the BRep artifact contract. Use `region: UpperHalf` for
an ellipsoid capped at its equator in local Z = 0. See the [half-ellipsoid
model](../../../fixtures/Regression/Geometry/BrepBench/ellipsoid-half.firmament).

The current release supports production routes, not an unrestricted general-purpose CAD kernel. Public native examples cover Box, Cylinder, Frustum, RoundedBox, line/arc profile extrusion and composition, bounded [Revolve](revolve.md), bounded [circular Sweep](sweep.md), ordered [Formed Wire](wire-form.md), semantic shaft/counterbore/countersink holes, slots, patterns, selected chamfer/fillet routes, hollow bodies, and a bounded cubic lattice. Consult the [support matrix](../reference/supported-features.md) before relying on a combination.

Analytic single solids use the same direct named declaration family: `Sphere Body { Radius: 7.5mm }`, `Cone Body { ... }`, and `Torus Body { ... }`. `Cone` includes a pointed zero-radius end. These forms round-trip as analytic AP242 surfaces, but they do not imply arbitrary Boolean or profile-composition support. The older `solid Body: Sphere { radius: ... }` spelling remains a compatibility input, not canonical authoring. Use the qualified [sphere](../../../fixtures/Canonical/Primitives/sphere.firmament), [pointed cone](../../../fixtures/Canonical/Primitives/pointed-cone.firmament), and [torus](../../../fixtures/Canonical/Primitives/torus.firmament) sources as the boundary examples.

Use named features and selectors, never raw internal B-rep IDs in native authoring. [`multiple-hole-dimensions-with-chamfer.firmament`](../../../fixtures/Canonical/PMI/multiple-hole-dimensions-with-chamfer.firmament) demonstrates two holes, an outer-boundary chamfer, and PMI surviving the same AP242 build. [`counterbore-shaft-diameter.firmament`](../../../fixtures/Canonical/PMI/counterbore-shaft-diameter.firmament) demonstrates a profile-composed part, pattern holes, a counterbore, a chamfer, and shaft-diameter PMI.

A face-local `Hole<Shaft>` or `Hole<Counterbore>` drilled from `+Z` or `-Z` on an unfinished
`Box` can open through a side. The counterbore can cross the edge even when the shaft
stays inside. Its shoulder stays on the selected entry side.

On a 50 mm wide Box, a 12 mm shaft with a 16 mm counterbore touches the right edge at
two different centre positions. At X = 17 mm the recess is tangent. At X = 19 mm the
shaft is tangent. Both leave zero thickness, so move the centre in or out. At X = 18 mm
only the recess opens through the side. At X = 22 mm both cuts open through it.

The shaft must overlap the stock. For a blind notch, use `Termination: Flat` and leave
material below the floor. Choose `ThroughAll` to cut through the plate. Countersinks and
drill points need an intact wall. Move those holes inward or use a cylindrical cut.

`HoleDiameter` on `Hole<Counterbore>` and `Hole<Countersink>` targets the shaft `Diameter`; `CounterboreDiameter` remains a distinct feature field and has no separate public PMI record kind in Preview 3. Pattern generation supports geometry as a semantic whole; authored names for generated instances are not a stable public instance-selector family in Preview 3.

### Circular hole families on composed profiles (current source)

A traced L profile or other admitted line/arc composition can carry
`Hole<Shaft>`, `Hole<Counterbore>` and `Hole<Countersink>`. Through holes enter on
`+Z`, or a validated coplanar `Span<Plane>`. Counterbore steps remain cylindrical;
countersinks use exact conical walls and circular trims. Both require a positive
shaft interval and strict interior material around the entry. Entry height is
resolved at the authored center. Unrelated bosses cannot lift a counterbore or
countersink above its plate, and a pocket-floor entry must fit the exposed floor. The planner checks
actual composed material through the cavity depth, so a nearby pocket or slot
cannot silently clip the entry. Cavities must be disjoint; breakout, touching
cavities, unsupported blind ends and oriented support adapters reject explicitly.

`HoleDiameter` attaches to the shaft wall patches, excluding the larger recess
and cone. AP242 preserves every shaft patch association. The GLB presentation
adapter displays all patches when they form one connected analytic cylindrical
wall; different axes and disconnected walls still require a multi-target
presentation. This does not change the engineering body.

See the [local bracket rehearsal](../code-native-bracket.md) for a typed
Template, two-Rect2 traced L, countersink and PDF-only reconstruction witness.

### Drilling a Box from below

Use `on: -Z` to open a hole on the bottom of a Box. Keep the same X and Y
you would use from above. For example, `center: Point2(2mm, 5mm)` puts the
mouth at (2, 5, 0) mm and the drill advances toward positive Z.

For a through hole, choose a shaft, counterbore or countersink. The recess
opens on the selected face. For a blind shaft, `end: Blind(3mm)` cuts 3 mm
of cylindrical wall plus the drill point. Leave enough stock for the tip,
or use `termination: Flat` for a flat floor at 3 mm. Keep the opening clear
of other holes and the plate edge.

## Boss

Direct Box stock and its semantic Hole host use the same bottom-anchored frame:
X/Y are centered and Z runs from 0 to height. Adding a direct Hole does not
recenter the stock. The earlier discrepancy in the
[LANG-BURN-X1 report](../../development/history/eras/08-domain-expansion.md) is historical;
the [stock-frame regression](../../../Aetheris.Kernel.Firmament.Tests/FirmamentV2SemanticHoleTests.cs)
checks host and materialized bounds. Profile/Compose construction uses its
explicit `from`/`to` interval.

`Boss` is the first-class finite profile feature for adding connected material. In Preview 3 it is declared inside the active profile-based `Compose` body, targets that body's top support (`On: Top`), consumes an already-admitted line/arc `Profile`, and extrudes outward along `+Z` by a positive `Height`. A `Compose` does not reopen or augment a separately declared direct `Box`; use a rectangular Base Profile when the stock is box-shaped.

```firmament
Compose Body {
    Base Stock { Profile: BaseProfile; From: 0mm; To: 10mm; Role: Stock }
    Boss MountBoss { On: Top; Profile: BossProfile; Height: 6mm }
}
```

The active Compose body is the semantic target. Relative `On: Top` resolves against the current semantic body state under the authored footprint: a later Boss over an earlier Boss therefore starts at the earlier Boss top, while a feature elsewhere on an exposed base plateau still resolves that plateau. Equal highest semantic supports fail with `feature-support-ambiguous:Top`; topology order is never a tie-break. Named `<feature>.Top` retains explicit support identity, and `Base.Top` explicitly selects the original Base operation. The boss footprint must overlap the selected support with a proper connected region. A disjoint or point-tangent footprint, missing profile, unsupported support, or non-positive height fails typed. Boss retains a stable `boss:<host>.<name>` identity, then lowers to the existing section-stack `Add` operation. It never emits an arbitrary second solid and does not introduce public Boolean authoring.

### Complete Boss + through-hole source

The following is a complete parseable file, including the required wrapper and admitted low-level circle Profile. `Hole<Shaft>` belongs inside the same Compose and uses `End: ThroughAll` (not `Through: true`):

```firmament
Model BossPlate {
    Units: mm
    Concept Struct Layout On XY {
        Rect2 Stock { Center: [0mm, 0mm]; Size: [50mm, 30mm] }
        Point2 C { Position: [0mm, 0mm] }
        Point2 E { Position: [8mm, 0mm] }
        Point2 N { Position: [0mm, 8mm] }
        Point2 W { Position: [-8mm, 0mm] }
        Point2 S { Position: [0mm, -8mm] }
        Circle2 BossCircle { Center: C; Radius: 8mm }
    }
    Profile BaseProfile Using Layout { Loop Outer {
        Stock.Bottom
        |> Stock.Right
        |> Stock.Top
        |> Stock.Left
        |> Close
    } }
    Profile BossProfile Using Layout { Loop Outer {
        Segment Q1 { Trace: BossCircle; From: E; To: N; Sweep: CounterClockwise }
        Segment Q2 { Trace: BossCircle; From: N; To: W; Sweep: CounterClockwise }
        Segment Q3 { Trace: BossCircle; From: W; To: S; Sweep: CounterClockwise }
        Segment Q4 { Trace: BossCircle; From: S; To: E; Sweep: CounterClockwise }
    } }
    Struct Plate { Compose Body {
        Base Stock { Profile: BaseProfile; From: 0mm; To: 6mm; Role: Stock }
        Boss MountBoss { On: Top; Profile: BossProfile; Height: 8mm }
        Hole<Shaft> ThroughBoss { On: +Z; Center: [0mm, 0mm]; Diameter: 5mm; End: ThroughAll; Role: MountingHole }
    } }
}
```

## Pocket

`Pocket` removes a profile from the active Compose body's top support. Its `depth` form deliberately leaves a floor:

```firmament
Compose Body {
    Base Stock { Profile: BaseProfile; From: 0mm; To: 10mm; Role: Stock }
    Pocket ElectronicsRecess {
        On: Top
        Profile: PocketProfile
        Depth: 4mm
        MinimumFloorThickness: 2mm
    }
}
```

Preview 3 admits only `On: Top` / `+Z`, an enclosed admitted line/arc profile, and a positive finite `Depth`. The compiler derives `hostThickness` from the unique Base interval and calculates `remainingFloor = hostThickness - Depth`. `Depth == hostThickness`, greater depth, and tolerance-close through depth fail as `firmament-pocket-through-depth`; a positive remaining floor below policy fails as `firmament-pocket-minimum-floor-thickness`. Diagnostics include feature, host, requested depth, host thickness, remaining floor, and required floor.

For a through cut, use `Pocket cable { on: Top; profile: cableProfile; end: ThroughAll }`.
This lowers to the existing `Remove` operation with `role: ThroughCut` across the
stock interval to the selected top support. Omit `depth` and
`minimumFloorThickness`; mixing termination policies is an error. A `depth`
that accidentally reaches through remains an error and never changes into a
through cut automatically.

Minimum-floor precedence is:

1. `MinimumFloorThickness` on the Pocket;
2. an active template `minimumFloorThickness` concept;
3. the existing template `minimumWallThickness` concept;
4. the documented Preview 3 bounded default of `1mm`.

Every supplied policy value must be positive and finite. Pocket retains a stable `pocket:<host>.<name>` identity and lowers through the existing section-stack `Remove` operation. A depth-based Pocket must retain its floor; explicit `end: ThroughAll` selects the admitted through-cut operation. This is not arbitrary solid subtraction.

### Complete rectangular Pocket source

`Rect2` exposes the four named corners and sides used below. This complete file creates 10 mm stock, a 4 mm pocket, and a 6 mm floor against a 2 mm requirement:

```firmament
Model PocketBlock {
    Units: mm
    Concept Struct Layout On XY {
        Rect2 Stock { Center: [0mm, 0mm]; Size: [40mm, 30mm] }
        Rect2 Recess { Center: [0mm, 0mm]; Size: [20mm, 14mm] }
    }
    Profile BaseProfile Using Layout { Loop Outer {
        Stock.Bottom
        |> Stock.Right
        |> Stock.Top
        |> Stock.Left
        |> Close
    } }
    Profile PocketProfile Using Layout { Loop Outer {
        Recess.Bottom
        |> Recess.Right
        |> Recess.Top
        |> Recess.Left
        |> Close
    } }
    Struct Block { Compose Body {
        Base Stock { Profile: BaseProfile; From: 0mm; To: 10mm; Role: Stock }
        Pocket RecessPocket { On: Top; Profile: PocketProfile; Depth: 4mm; MinimumFloorThickness: 2mm }
    } }
}
```

To author a block containing both features, declare all three profiles in one `Concept Struct ... On XY`, then place both the documented `Boss` and `Pocket` declarations after the unique `Base` in the same Compose. `Base` cardinality is validated explicitly; zero or multiple Base operations produce `compose-role-cardinality:Base:expected=1:actual=<n>`, never a raw LINQ exception. Apply post-construction `EdgeFinish` in `Modify Body`; its semantic profile target is such as `BaseProfile.Outer`, not the primitive-only `Boundary` selector.

The canonical [Boss + Pocket block](../../../fixtures/Canonical/Features/Boss/boss-pocket-block.firmament) combines a cylindrical boss, through shaft hole, and shallow rectangular pocket using public Firmament only. The focused [rectangular Pocket](../../../fixtures/Canonical/Features/Pocket/rectangular-pocket.firmament) reinforces finite depth and minimum-floor intent. Existing lower-level `Compose Add` / `Remove` remains compatible for bounded blockout work.

For readable local geometry, start with the [line/arc Concept Path](../../../fixtures/Canonical/Profiles/concept-path-line-arc-profile.firmament). The [profile-delta recess](../../../fixtures/Canonical/Profiles/profile-delta-recess-extrusion.firmament) then shows that semantic `ProfileDelta` programming is not Sheet-Metal-specific: a Table row, `with` override, and typed Template modify an ordinary extruded profile.

For geometry that already exposes named spans, prefer the finite [Profile pipeline flagship](../../../fixtures/Canonical/Pipeline/profile-pipeline-flagship.firmament). `Stock.Bottom |> Stock.Right |> Stock.Top |> Stock.Left |> Close` inherits segment identities and derives endpoint continuity and orientation from the named source geometry. The [mixed line/arc witness](../../../fixtures/Canonical/Pipeline/line-arc-profile.firmament), [inner-loop witness](../../../fixtures/Canonical/Pipeline/profile-with-inner-loop.firmament), [open Concept Path](../../../fixtures/Canonical/Pipeline/open-path.firmament), and [whole-loop trace](../../../fixtures/Canonical/Pipeline/traceloop-profile.firmament) exercise the same resolved Profile/Path boundary. Pipelines also support named endpoint selection with `from`/`to` and arc traversal with `Reverse`; see [syntax](../reference/language/profiles.md#layouts-and-loops). Use manual `Segment` declarations when deliberate low-level control or debugging requires them.

Sheet Metal has its own `Hole Name` syntax for planar circular openings; countersink and counterbore forms are Model-domain features and deliberately fail in Sheet Metal rather than being ignored.

## Box face rims with holes

```firmament
Model Mount {
    units: mm
    Box Body { size: [60mm, 40mm, 10mm] }
    Modify Body {
        Hole<Shaft> Bore { on: +Z; center: [0mm, 0mm]; diameter: 8mm; end: ThroughAll }
        EdgeFinish<Fillet> TopEdge { face: +Z; target: Boundary; radius: 1mm }
    }
}
```

This constructs the four top-edge cylindrical fillets and the through hole in
one enclosed body. The cylinders meet at exact elliptical corner seams, matching
the existing direct-intersection two-edge fillet construction. The vertical
corners stay sharp; this does not request a spherical whole-box corner blend.
The stock remains centered in XY with its bottom at Z=0.

Use any of the six axis faces for one complete `Boundary` fillet or chamfer.
A Box can mix `+Z` `ThroughAll` shafts, counterbores and countersinks with or
without a rim finish. Allow at least 0.01 mm between openings and between
each opening and the retained outer edge. Clearance uses the larger entry
diameter for counterbores and countersinks. With a side or bottom rim, the
planner also checks the exit and the full cutting path against the finished rim.
Changing the rim face leaves the recess on top. For example, on a 60 mm wide
Box with a 1 mm +X fillet, the flat top ends at X = 29 mm. An 8 mm counterbore
needs its centre at X ≤ 24.99 mm to clear that rim. Move the centre inward or
reduce the counterbore diameter or fillet radius if the opening is too close.

The radius must be positive, smaller than the stock depth measured from the
selected face, and smaller than half the face width and height. Mixed blind or
side-entry holes, multiple rim finishes, Region operations, and intersections
between holes and the finished rim are outside this combination.

The [shaft/counterbore witness](../../../fixtures/Regression/Fillet/top-boundary-with-counterbore.firmament)
uses the ordinary authoring and AP242 paths. Explicit supported PMI is retained.

### Finish one Box edge

Every original straight Box edge is identified by its two perpendicular
stock faces. In Helios, switch to **Edges**, click that line, and choose
**Fillet selected edge** or **Chamfer selected edge**. For example, this replaces
the complete rim finish in the model above with a single fillet at the
intersection of `-Y` and `+Z`:

```firmament
EdgeFinish<Fillet> FrontEdge { face: -Y; target: SharedEdgePlusZ; radius: 1mm }
```

Use `SharedEdgePlusX`, `SharedEdgeMinusX`, and the corresponding Y or Z targets
to name the second face. A Box with through holes accepts one such finish.
A shaft, counterbore or countersink can enter from any of the six stock faces.
The two signs of a face use the same centre coordinates. Use Y and Z for an
X face, X and Z for a Y face, and X and Y for a Z face.

Leave clearance for the entire recess at the entry and the shaft at the exit.
If the preview refuses the cut, reduce the radius or chamfer distance, or move
the hole farther from the edge. This combination requires disjoint through
holes. Blind holes, intersecting bores and a second finish are unsupported.

The [drilled plate](../../../fixtures/Regression/Fillet/drilled-box-single-edge.firmament) combines a
bottom countersink, a side counterbore and one fillet. Its two diameter
requirements attach to the shaft walls.

## Compose with traced faces

Use face-based `Compose` to build a solid from named analytic face regions.
The source declares the supports in a `Concept Struct`, derives shared trims,
and traces the face regions that form the material boundary.

The [sphere lens](../../../fixtures/Canonical/BoundaryCompose/sphere-lens.firmament)
uses two sphere faces with `keep: Inside(...)`. The
[exterior of overlapping spheres](../../../fixtures/Canonical/BoundaryCompose/spheres-union.firmament)
uses the same guides with `keep: Outside(...)`.

- A construction `Sphere` takes `center: [x, y, z]` and `radius`. A construction
  `Box` takes `min: [x, y, z]` and `max: [x, y, z]`.
- `Circle3` takes `intersection: [supportA, supportB]`. The admitted pairs are two
  spheres or a sphere and a plane, including `Box.Top`. A referenced support in
  the same Concept Struct may use its local name.
- In `Compose`, a `Face` names its support with `trace`. A trimmed face also
  references the shared circle with `trim` and chooses the retained region with
  `keep`. Use `Inside(sphere)` or `Outside(sphere)` on the appropriate support.
  Both faces of a sphere pair use the same keep choice, and each refers to the other sphere.
- A [spherical pocket](../../../fixtures/Canonical/BoundaryCompose/sphere-pocket.firmament)
  includes all six box faces. The top keeps the region outside the sphere and the
  bowl keeps the sphere below the top plane. `orientation: Reverse` points the
  bowl's normal into the cavity. The top and bowl share the rim edge.

The `Circle3` supports must cross in one positive-radius circle. Tangency,
containment in a sphere pair, and cavities that reach another stock face are
refused. The face-based route produces one oriented shell with face-local trims
and exports it to STEP AP242.

### Spherical caps, through bores, and crossed cylinders

- A [spherical cap](../../../fixtures/Canonical/BoundaryCompose/hemisphere.firmament)
  traces the sphere `Above(plane)` or `Below(plane)` and the disk on the plane
  `Inside(sphere)`. The disk points away from the cap. Use `orientation: Reverse`
  when keeping the sphere on the positive side of the plane normal.
- A construction `Cylinder` takes an `Axis` reference and a `radius`. It
  publishes `.Wall`. With `from` and `to` stations it also publishes the
  outward-facing `.Start` and `.End` disks.
- `CurveSet3` derives the branches of an admitted support intersection using
  `intersection: [supportA, supportB]`. Use the same named trim on the
  participating faces. The compiler can split retained regions into more than
  one face and splits trim curves at their shared vertices.
- A [coaxial bore](../../../fixtures/Canonical/BoundaryCompose/napkin-ring.firmament)
  or [offset bore](../../../fixtures/Canonical/BoundaryCompose/offset-hole-sphere.firmament)
  keeps the sphere outside the cylinder and the reversed cylinder wall inside
  the sphere. The bore must cover the point obtained by projecting the sphere
  center into a cross-section of the cylinder and clear the projected sphere
  silhouette. A finite bore must extend past both poles along its axis.
  Coaxial trims are circular. The offset case uses polynomial STEP trims fitted
  to the intersection with a bounded error.
- The [common region](../../../fixtures/Canonical/BoundaryCompose/steinmetz-common.firmament)
  of two crossed cylinders keeps both walls inside the other cylinder. The
  [combined exterior](../../../fixtures/Canonical/BoundaryCompose/steinmetz-union.firmament)
  keeps both walls outside and includes all four disks. Equal radii with
  intersecting perpendicular axes give two intersection ellipses that split at
  their shared vertices. Unequal radii on offset perpendicular axes also work
  when the cylinders share a crown. The four intersection branches meet at
  that crown. STEP stores these branches as bounded cubic trims on analytic
  cylinders. `AllOf` also admits equal-radius perpendicular cylinders with
  offset axes. The
  [grazing intersection](../../../fixtures/Canonical/BoundaryCompose/grazing-cylinders.firmament)
  keeps one patch of each analytic cylinder with four fitted trim branches.
  When the [axes nearly meet](../../../fixtures/Canonical/BoundaryCompose/equal-cylinders-crossing-a-hair-apart.firmament),
  the compiler uses shorter spans near sharp bends.
  `AllOf` and `AnyOf` admit offset perpendicular or oblique axes when the
  cylinders' radial intervals along their common perpendicular overlap
  without either containing the other. The
  [askew union](../../../fixtures/Regression/Boolean/BrepBench/skew-cylinders-united.firmament)
  retains both cylinder walls outside the shared junction and all four ends.
  The four smooth branches meet at the two turning heights and export as
  bounded, non-rational cubic trims. The cylinder ends must clear the crossing.

### Select a region from Concept volumes

Use `region` on `Compose` to derive the shared trim and decide which wall and
cap regions form the body. `AllOf(A, B)` retains the volume shared by both
guides. `AnyOf(A, B)` retains the volume covered by either or both guides.
`Except(Stock, Tool)` retains stock outside the cutter for a supported
spherical dish, enclosed spherical or box void, or undercut counterbore.

```firmament
Compose Body { region: AnyOf(Layout.Main, Layout.Branch) }
```

The [tee exterior](../../../fixtures/Canonical/BoundaryCompose/tangent-tee-union.firmament)
and [common tee](../../../fixtures/Canonical/BoundaryCompose/tangent-tee-common.firmament)
use the same two construction cylinders. The compiler derives their shared
junction, assigns each retained face its boundary and builds one oriented shell.
The same selector works for two intersecting Concept spheres.

`AnyOf` supports [a coplanar chain of spheres](../../../fixtures/Regression/Boolean/BrepBench/chain-of-three-balls.firmament)
or a [ring of spheres generated by a Pattern](../../../fixtures/Regression/Boolean/BrepBench/ring-of-balls.firmament).
Use 3–64 spheres with centers in one plane and transverse overlaps that form a
connected cluster. Each overlap occupies a separate cap on its sphere. Wrap
the selection in `Above(AnyOf(...), Plane)` or `Below(AnyOf(...), Plane)` to
cut through all centers when the section has a single perimeter, as in the
[halved chain](../../../fixtures/Regression/Boolean/BrepBench/chain-of-three-balls-halved.firmament).

`AllOf` admits four equal spheres centered on a regular tetrahedron whose
side equals their radius. The [Reuleaux tetrahedron](../../../fixtures/Regression/Boolean/BrepBench/reuleaux-tetrahedron.firmament)
keeps four spherical faces and six exact circular edges.

For a [sealed rectangular body](../../../fixtures/Regression/Shell/BrepBench/box-hollowed.firmament),
use `Except(Stock, Cavity)` with two axis-aligned Concept boxes. The inner box
must clear all six stock faces. Touching or crossing a wall is rejected.

`Except(Outside, Inside)` accepts two Concept spheres when the inner sphere
clears the outer one everywhere. Their centers can differ. Put multiple
disconnected parts in an Assembly, as in the
[nested shells](../../../fixtures/Regression/Boolean/BrepBench/nested-shells.firmament).

To cut a [spherical shell](../../../fixtures/Canonical/BoundaryCompose/spherical-shell.firmament)
at a plane, use `Below(Except(Outside, Cavity), Mouth)` or `Above(...)`.
The plane must cut the outer sphere. Where it crosses the cavity, the rim
is an annulus. If the cavity is wholly on the retained side, the disk stays
closed and STEP preserves the enclosed void. If the cavity is wholly on the
discarded side, only the solid cap remains. A plane tangent to the cavity
is rejected. STL checks each declared boundary separately for closure and
requires inward winding on the cavity.

The [undercut counterbore](../../../fixtures/Regression/Boolean/BrepBench/countersink-undercutting-a-counterbore.firmament)
uses `Except(Disc, AnyOf(Counterbore, Shaft, Mouth))`. Its Concept guides are a
vertical stock cylinder, a concentric counterbore, an offset blind shaft, and
a conical frustum from the shaft to the counterbore floor. The frustum mouth
crosses the counterbore wall at the floor. The compiler keeps a planar floor
and an opposing planar ceiling, joined to analytic cylinder and cone walls by
shared circular arcs.

The [ice-cream cone](../../../fixtures/Canonical/BoundaryCompose/ice-cream-cone.firmament)
uses `AnyOf` with a Concept sphere and cone. The cone guide takes an `axis`,
a positive base `radius`, and increasing `from` and `to` stations for the
apex and base. The sphere must be centered on the axis beyond the base and
tangent to the cone along its base rim. The result has a cone wall and a
spherical cap sharing that rim.

- [Ball in a band](../../../fixtures/Canonical/BoundaryCompose/ball-in-band.firmament)
  uses `AnyOf` with a sphere and a coaxial cylinder at least as wide. The
  cylinder's ends cut the sphere on opposite sides of its center. The exposed
  sphere caps share circular boundaries with the annular cylinder ends.
- [Torus in a drum](../../../fixtures/Canonical/BoundaryCompose/torus-in-drum.firmament)
  uses `AnyOf` with a ring torus and a coaxial cylinder that contains the full
  outer diameter. The cylinder ends cut the tube on opposite sides of the
  torus center. A construction `Torus` takes an `axis`, `majorRadius`, and
  `minorRadius` and is centered on the axis origin.
- [Torus through a slab](../../../fixtures/Canonical/BoundaryCompose/torus-through-a-square-slab.firmament)
  uses `AnyOf` with a vertical ring torus and a box. The box sides must
  contain the torus's full diameter and may touch its outer equator. Its top
  and bottom cut the tube on opposite sides of its center and leave four
  circular junctions with the exposed torus patches.
- [Inscribed cylinder through a block](../../../fixtures/Canonical/BoundaryCompose/cylinder-inscribed-through-a-cube.firmament)
  uses `AnyOf` with a box and a cylinder centered on one of its axes. The
  cylinder must touch all four side planes from inside and extend past both
  end planes. Each side stays a whole face. The ends retain the four corners
  around each exposed stub.
- [Cube midsphere](../../../fixtures/Canonical/BoundaryCompose/midsphere-common.firmament)
  uses `AllOf` with a cube and a concentric sphere tangent to the cube's edge
  midpoints. Six planar disks share quarter-circle trims with eight spherical
  patches. Each edge midpoint is a vertex shared by four faces.
- [Knife-edge dish](../../../fixtures/Canonical/BoundaryCompose/knife-edge-dish.firmament)
  uses `Except(Cylinder, Sphere)`. The cutter has the cylinder's radius and
  is centered on its `to` end. Stock must extend below the bottom of the
  dish. The cylinder wall and reversed hemisphere share the upper rim.

Most region selectors take two distinct guides. A [rounded pipe corner](../../../fixtures/Canonical/BoundaryCompose/round-cornered-pipe.firmament)
uses `AnyOf(inlet, outlet, corner)` with two finite cylinders and a sphere.
Each cylinder has the sphere's radius and one end centered on the sphere.
The axes meet at a non-collinear angle, and the far ends must clear the sphere
and the intersection of the cylinder walls. The outside of the turn is a
spherical patch between two great semicircles. The inside walls share a
half-ellipse at the angle bisector, and the far ends are flat.

A [coil and leaning rod](../../../fixtures/Canonical/BoundaryCompose/coil-united-with-a-leaning-rod.firmament)
uses `AnyOf(coil, rod)` with a Concept `Coil` and a finite Concept `Cylinder`.
Use `sectionPlane: Radial` on the coil. The section plane contains the winding
axis and rotates with the winding. `axis` sets the center and height of the
first turn, `reference` sets the radial start direction, and `radius` measures
from the axis to the disk center. `sectionRadius` sets the disk radius. The
pitch is the signed rise per turn, and its magnitude must exceed the section
diameter. This route accepts up to eight turns.

The compiler traces closed contacts on the two walls and shares each trim
between them. The coil uses non-rational spline patches and the rod remains
analytic. Each contact must fit in its own winding interval and on a separate
half of the rod wall, clear of the guides' end caps. The route rejects contacts
that cross these chart limits.

Sphere pairs and cylinder pairs
use the same geometric limits as face-based Compose where explicit trims
are available. A region can also use `AnyOf` with two `Above(Support, Plane)`
arguments that share a [sphere](../../../fixtures/Canonical/BoundaryCompose/half-balls-overlapping.firmament)
or [ring torus](../../../fixtures/Canonical/BoundaryCompose/half-tori-overlapping.firmament).
Both planes must pass through the support center and meet at a right angle.
For a torus, one plane contains the axis and the other is perpendicular to it.
Each `Above` keeps the side pointed to by its plane normal. The compiler traces
the retained patches on the common support and closes the plane cuts.
Other mixed pairs and nested selectors are rejected. Use `region` or explicit
`Face` declarations in a Compose block.
Use `Circle3` or `CurveSet3` with explicit `Face` declarations to name a
supported trim and control the retained faces yourself.

The overlapping halves, torus through a slab, inscribed cylinder, grazing
union, and nearly intersecting cylinder examples export as STEP solids and
support native STL. Mesh faces reuse the same samples along shared trims.

### Offset a Concept region

`Offset(region, distance)` derives a parallel boundary from Concept guides
inside `Compose`. A positive length grows the material and a negative length
shrinks it. The compiler constructs the result directly. It rejects zero
distance and unsupported combinations of guides.

```firmament
Model Expanded {
  units: mm
  Concept Struct Layout {
    Box Stock { min: [0mm, 0mm, 0mm]; max: [10mm, 8mm, 6mm] }
  }
  Compose Body { region: Offset(Layout.Stock, 1mm) }
}
```

- A [box](../../../fixtures/Regression/Offset/BrepBench/parallel-box.firmament)
  grows with cylindrical edges and spherical corners. Shrinkage moves its
  planes inward and must leave three positive dimensions.
- An [elliptic cylinder](../../../fixtures/Regression/Offset/BrepBench/parallel-oval.firmament)
  uses `origin` at the base, `radii: [a, b]` along X and Y, and `height` along
  positive Z. Growth rounds both rims. Shrinkage trims the inward parallel
  where its branches meet beyond the first cusp. The cusp itself is rejected.
- For a [plane-cut cylinder](../../../fixtures/Regression/Offset/BrepBench/grown-cut-cylinder.firmament)
  use `Offset(Below(Layout.Stock, Layout.End), growth)`. The cylinder must
  have a finite span along positive Z. The upward plane must cut the whole
  cylinder above the base. Only positive growth is supported.
- An [origin-centered spheroid](../../../fixtures/Regression/Offset/BrepBench/oblate-spheroid-grown.firmament)
  uses `Ellipsoid` with `radii: [a, a, c]`. In a
  [box with a cavity](../../../fixtures/Regression/Offset/BrepBench/parallel-cavity.firmament),
  `Offset(Except(Layout.Stock, Layout.Void), shift)` moves the spheroid
  opposite to the box. The cavity must stay strictly inside the box.
  Inward spheroid offsets must stay below the least radius of curvature.

Curved parallels can use non-rational spline fits checked against the
normal displacement. These constructions do not accept arbitrary solid
or imported face selections.

### Compose a round box with a toroidal bore

`RoundBox` and `Bore<Toroidal>` in one `Compose` describe a rounded
exterior with a blind recess or a through opening. The
[blind bored block template](../../../fixtures/Regression/Offset/BrepBench/blind-bored-block-grown.firmament)
builds the final boundary directly from its guides.

- `RoundBox` takes a Concept Box as its `core` and the rounding `radius`.
  The radius extends the box on each side, with planes over the core faces,
  cylindrical edges and spherical corners.
- `Bore<Toroidal>` selects `Stock.Top` through `on`. The `lip` is an
  upward Torus whose upper ring sits on that top flat. Choose either a
  `floor` on an upward Plane strictly below the lip and above the bottom
  of the stock, or [`to: Stock.Bottom`](../../../fixtures/Regression/Offset/BrepBench/grown-plate.firmament)
  for a matching lip at the opposite end. If the two openings close,
  each retains its own pole.
- The mouth follows the inner upper branch of the torus until the floor,
  a toroidal pole, or the vertical tangent. A surviving vertical wall is
  cylindrical. A pole terminates the face at a vertex.
- The complete mouth circle must lie strictly inside the top flat.

### Compose with a paraboloid

A `Paraboloid` in a `Concept Struct` uses the `axis` origin as its vertex and
the axis direction as its opening direction. `focalLength` is the positive
distance from the vertex to the focus. `height` is the cap station measured
from the vertex. At station `z`, the section radius satisfies
`r² = 4 × focalLength × z`.

- [Clip the tip with a plane](../../../fixtures/Canonical/BoundaryCompose/paraboloid-tip-a-ten-thousandth-high.firmament)
  using `AllOf(Paraboloid, Plane)`. The plane normal points back along the
  paraboloid axis. Its station must be above the vertex and at or below the cap.
- [Combine the paraboloid with a box](../../../fixtures/Canonical/BoundaryCompose/paraboloid-tip-on-face.firmament)
  using `AnyOf(Paraboloid, Box)`. The paraboloid opens along `+Z`. Its vertex
  sits inside the box or on its bottom, and the wall crosses the top face in
  a circle clear of the box sides.
- [Combine the paraboloid with a sphere](../../../fixtures/Canonical/BoundaryCompose/ball-in-a-paraboloid-cup.firmament)
  using `AnyOf(Paraboloid, Sphere)`. The sphere center sits at the cap center.
  Its lower hemisphere fits inside the paraboloid and leaves a positive-width
  ring around the equator. The vertex may touch the sphere internally.

STEP carries the paraboloid as an exact polynomial quadric with circular
trims. Native STL samples the interior of the wall, including when the tip
height is below the mesh chord tolerance.

### Cap one sheet of a hyperboloid

Declare a `Hyperboloid` guide with an axis, `axialSemiAxis`, `radialSemiAxis`,
and `height`. The axis origin is the center of the two sheets. The selected
sheet starts one axial semiaxis along the axis, and `height` is measured from
that pole. Use `AllOf` with a perpendicular plane facing the pole, between
the pole and the end of the guide. STEP carries the wall as a revolution of
an exact bounded hyperbola with a shared circular cap rim. See the
[two-sheet hyperboloid cap](../../../fixtures/Regression/Geometry/BrepBench/hyperboloid-of-two-sheets.firmament).

### Compose a sphere and cylinder at Viviani's curve

Use a cylinder with half the sphere radius. Its axis is offset from the
sphere center by the cylinder radius, and its two ends extend past the sphere.
[Common](../../../fixtures/Canonical/BoundaryCompose/viviani-common.firmament)
uses `AllOf(Sphere, Cylinder)` and
[union](../../../fixtures/Canonical/BoundaryCompose/viviani-union.firmament)
uses `AnyOf(Sphere, Cylinder)`. Both support native STL and keep one continuous face fan at the
crossing. The compiler splits the two lobes into shared trim edges on the
analytic sphere and cylinder.

### Opt into a pinched boundary for a benchmark

`unsafe: Pinched` in a region `Compose` opts into a boundary with disconnected
face fans at a vertex. STEP files from this route carry a benchmark-only header
description. Production solid and watertight STL workflows require one face
fan at every vertex. STL export checks for disconnected fans before refining
the surface mesh. A finer tolerance cannot remove a topological pinch.

- [Hollow cone with a shared apex](../../../fixtures/Canonical/BoundaryCompose/cone-hollowed-to-a-thousandth-wall.firmament)
  uses `Except(OuterCone, InnerCone)`. The cones share their axis, apex, and
  base plane, with a positive-width base annulus.
- [Horn torus](../../../fixtures/Regression/Geometry/BrepBench/horn-torus.firmament)
  uses a `Torus` guide with equal major and minor radii. Two surface fans meet
  at the cusp on the axis.
- [Viviani cut](../../../fixtures/Canonical/BoundaryCompose/viviani-cut.firmament)
  uses `Except(Sphere, Cylinder)` with the same guide placement as the
  manifold cases.
- [Villarceau half-torus](../../../fixtures/Canonical/BoundaryCompose/villarceau-half-torus.firmament)
  uses `AllOf(Torus, Plane)`. The plane passes through the torus center and
  the sine of its tilt from the equatorial plane equals `minorRadius / majorRadius`.
  The plane normal selects the retained side. Two exact circles bound the cut.

### Spherical pocket shortcut

Use `Pocket<Spherical>` inside `Modify` to place a spherical recess on a
size-based box. The compiler derives the same rim and face regions as the
explicit traced-face construction.

```firmament
Model SphericalSeat {
  units: mm
  Box Stock { size: [20mm, 20mm, 10mm] }

  Modify Stock {
    Pocket<Spherical> Seat {
      on: Stock.Top
      at: [0mm, 0mm]
      radius: 5mm
      depth: 5mm
    }
  }
}
```

- `at: [x, y]` locates the rim center in the top face's centered XY frame.
- `radius` is the sphere radius. `depth` is measured inward from the top to
  the bottom of the bowl. Set `depth` equal to `radius` for a hemisphere.
- A pocket admits a positive depth smaller than the sphere diameter. The
  bowl and its rim must clear every other box face. The shortcut currently
  admits one pocket on `Stock.Top`.

[Buildable fixture](../../../fixtures/Canonical/BoundaryCompose/spherical-pocket-shortcut.firmament)

On a sphere centered at the model origin, use `center` for the cutter's
`Point3` center and `radius` for its cutting radius. Put the pockets in a
single `Modify` of the sphere, directly or through a keyed `Pattern`. The
compiler supports 4–128 cutters whose centers lie outside the stock sphere
and whose directions surround its center. Each cutter must cross the sphere
and stay clear of neighboring pockets. The retained stock and bowls use
analytic spherical faces that share exact circular rims.

[Buildable patterned golf-ball fixture](../../../fixtures/Regression/Boolean/BrepBench/golf-ball.firmament)

## Intentional Boolean boundary

Public `Union`, `Subtract`, `Intersect`, and general CSG trees are outside
Firmament's material construction model. The `Pocket` profile feature produces
a finite prismatic recess. Spherical recesses use `Pocket<Spherical>` or the
explicit traced-face construction above.
