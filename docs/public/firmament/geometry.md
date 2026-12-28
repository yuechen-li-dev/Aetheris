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

The following is a complete parseable file. `Hole<Shaft>` belongs inside the same Compose and uses `End: ThroughAll` (not `Through: true`):

```firmament
Model BossPlate {
    Units: mm
    Concept Struct Layout On XY {
        Rect2 Stock { Center: [0mm, 0mm]; Size: [50mm, 30mm] }
        Circle2 BossCircle { Center: [0mm, 0mm]; Radius: 8mm }
    }
    Profile BaseProfile Using Layout { Loop Outer {
        Stock.Bottom
        |> Stock.Right
        |> Stock.Top
        |> Stock.Left
        |> Close
    } }
    Profile BossProfile Using Layout { Loop Outer { BossCircle |> TraceLoop } }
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

### An axis is a point and a direction

`Axis(point, direction)` is a value. Write it wherever a field takes an axis, or
declare it once and use its name. Both mean the same:

```firmament
Axis Main { origin: [0mm, 0mm, 0mm]; direction: +Z }
Cylinder Disc { axis: Main; radius: 20mm; from: 0mm; to: 5mm }
Cylinder Cross { axis: Axis([0mm, 0mm, 10mm], [1, 0, 0]); radius: 2mm; from: -30mm; to: 30mm }
```

- The direction is `+X`, `-X`, `+Y`, `-Y`, `+Z`, `-Z` or a vector of any length
  except zero.
- An axis has a sense. `from` and `to` are measured from the point along the
  direction, and positive turns are counterclockwise when it points at you.
  Turning the axis round moves a volume that has stations. A cylinder without
  them stays where it is.
- Declare the axis when several things share it. A shared name says that they
  are coaxial, and a change moves them together.
- This works in a `Concept Struct` and a `Model`, including `about:` of a
  `Revolve` and of a `Radial Pattern`. Assembly placements take named frames.

### Spherical caps, through bores, and crossed cylinders

- A [spherical cap](../../../fixtures/Canonical/BoundaryCompose/hemisphere.firmament)
  traces the sphere `Above(plane)` or `Below(plane)` and the disk on the plane
  `Inside(sphere)`. The disk points away from the cap. Use `orientation: Reverse`
  when keeping the sphere on the positive side of the plane normal.
- A construction `Cylinder` takes an [axis](#an-axis-is-a-point-and-a-direction)
  and a `radius`. It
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

### Combine Concept volumes with a region

`region` builds a solid from any mix of `Sphere`, `Box`, `Cylinder`, `Cone`,
`Frustum` and `Torus` volumes:

| Form | Keeps |
| --- | --- |
| `AnyOf(A, B, ...)` | what lies in at least one of them |
| `AllOf(A, B, ...)` | what lies in all of them |
| `Except(A, B, ...)` | `A` without everything after it |
| `Above(A, Plane)`, `Below(A, Plane)` | the part of `A` on that side of the plane |

They nest to any depth, in any order, and the volumes may point any way. A
Pattern of volumes counts as one operand.

```firmament
Compose Body {
    region: Except(AnyOf(Layout.Disc, Layout.Neck), Layout.Bore, Layout.Cross, Layout.Bolts)
}
```

`Layout.Bolts` is a Pattern. A Pattern of volumes is one operand, so a ring of
holes needs one hole and one line:

```firmament
Cylinder Bolt { axis: Axis([15mm, 0mm, 0mm], +Z); radius: 3mm; from: 0mm; to: 5mm }
Radial Pattern Bolts { source: Bolt; about: Main; count: 6; angle: full }
```

See [Patterns of holes and volumes](patterns.md#patterns-of-holes-and-volumes).

A Profile is a volume too. Write it as you would write the body, inside the
`Concept Struct`:

```firmament
Extrude Sheet { profile: Outline; from: 0mm; to: 3mm; round: 1mm }
Revolve Cup { profile: Meridian; about: Main; at: [43mm, 0mm, 0mm] }
```

- The Profile is made of lines and circular arcs. It may have openings and
  recesses.
- `round:` rounds the rims of both ends of an `Extrude`. Half the height makes a
  full round. A sharp inside corner has to be rounded in the Profile first.
- A `Revolve` turns once round an axis in the plane of its Profile.
- `at:` moves the volume by a point, so a Pattern can lay it out:
  `Pattern Cups over Part.Sites { site => Revolve Cup { ...; at: site } }`.

See the [cup tray](../../../fixtures/Regression/Region/cup-tray.firmament) and
the [pivot bracket](../../../fixtures/Regression/Region/pivot-bracket.firmament).

- Volumes may overlap, contain each other, repeat, or lie flush. Flush faces
  become one face, so a cutter needs no extra length to break through.
- Faces that only touch from within are fine: a
  [peg against the inside of a wall](../../../fixtures/Regression/Region/peg-beside-block.firmament)
  leaves the wall whole.
- A volume cut out of the inside becomes a void. There may be several.
- Junctions are lines, circles and ellipses where the surfaces allow it, and
  cubic splines within 0.00001 mm of both surfaces elsewhere. The faces stay
  planes, cylinders, cones, spheres and tori.
- Faces are named after their volume, such as `Layout.Neck.Wall`. When several
  come from one surface, the later ones are `.2`, `.3` and so on. Edges
  where two volumes meet are `Body.Junction`.
- A sphere, torus or cone face that has no simple outline is split along a plane
  through its axis. The seam lies on the surface and changes no geometry.

#### Rounds where volumes meet

Name the two volumes, as a drawing does with its `R2 TYP`:

```firmament
Modify Body {
    EdgeFinish<Fillet> Toe { where: Web meets Plate; radius: 2mm }
    EdgeFinish<Fillet> Collar { where: Boss meets Web; radius: 2mm }
}
```

- An inside corner is filled, and the rim of a cut is rounded off. A pattern may
  be named and stands for all of its sites.
- A round goes on past a corner of the volumes and is mitred there. Two rounds
  may cross.
- The round is an exact cylinder, torus or sphere. That takes planes, surfaces
  about one axis, and cylinders or planes that run along each other. Other
  junctions, such as a pipe with a branch, are refused with
  `junction-round-inexact` and the names of the two faces.

A region is one solid. The compiler refuses, and names the place, when:

| Code | Meaning |
| --- | --- |
| `region-empty` | nothing is left |
| `region-unbounded` | a volume without an end remains, such as a cylinder without `from` and `to` |
| `boundary-compose-region-apart` | the parts do not overlap. Put separate parts in an Assembly |
| `region-pinched` | the solid touches itself along an edge |
| `pinched-opt-in-required` | the solid touches itself at one point |
| `region-contact` | two surfaces run so close together that they cannot be told apart. Make them flush, or move one |

Good examples are the [bored hub](../../../fixtures/Regression/Region/bored-hub.firmament),
the [leaning ball and post](../../../fixtures/Regression/Region/ball-and-post.firmament),
the [tee](../../../fixtures/Canonical/BoundaryCompose/tangent-tee-union.firmament),
the [ring of balls](../../../fixtures/Regression/Boolean/BrepBench/ring-of-balls.firmament) and the
[hollow box](../../../fixtures/Regression/Shell/BrepBench/box-hollowed.firmament).

For a `Paraboloid`, `Hyperboloid` or `Coil`, `region` takes only certain pairs.
Those cannot be nested.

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

Use `region` or explicit
`Face` declarations in a Compose block.
Use `Circle3` or `CurveSet3` with explicit `Face` declarations to name a
supported trim and control the retained faces yourself.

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
