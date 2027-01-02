# Solids and features

A mechanical Model has **one material body**. You make it from a primitive, an
extruded Profile or a `Compose`, and then apply features to it. A second body in
the same Model is rejected at its declaration, never silently discarded. Separate
objects belong in separate parts of an [assembly](assemblies-and-motion.md).

## Primitives

| Primitive | Fields | Placement |
| --- | --- | --- |
| `Box` | `size: [x, y, z]` | centred in X and Y, from Z = 0 up |
| `Cylinder` | `radius`, `height` | axis on Z, from Z = 0 up |
| `Cone`, `Frustum` | `bottomRadius`, `topRadius`, `height` | axis on Z, from Z = 0 up; `topRadius: 0mm` gives a point |
| `Sphere` | `radius` | centred on the origin |
| `Torus` | `majorRadius`, `minorRadius` | centred on the origin, axis on **Y** |
| `RoundedBox` | `size`, `cornerRadius` | centred on the origin in all three axes; vertical corners rounded |
| `Ellipsoid` | `radii: [x, y, z]` (semi-axes, not diameters) | centred on the origin |
| `Polyhedron<N>` | `edgeLength` | centred on the origin |
| `ConvexHull` | `points` | uses the supplied `Point3` coordinates |

The placements are not uniform. In particular, `Torus` lies in the XZ plane, and
`RoundedBox` is centred where `Box` sits on the XY plane. Check bounds with
`aetheris measure` when it matters, and place parts in assemblies through frames
and mates rather than relying on primitive origins.

`Polyhedron<N>` is a regular convex solid with `N` faces: 4, 6, 8, 12 or 20.
`Polyhedron<6>` has axis-aligned faces and `Polyhedron<8>` axis-aligned
vertices. Other counts reject.

`Ellipsoid` is an exact quadric. It is exported to STEP as exact rational patches
and recovered as an ellipsoid on reimport. It is symmetric; an egg shape needs a
different construction.

Use [`Ellipsoid<Hollow>`](../../../../fixtures/Regression/Shell/BrepBench/spheroid-wall.firmament)
for a sealed spheroid with constant wall thickness measured along the surface normal.

```firmament
Model Vessel {
  units: mm
  Ellipsoid<Hollow> Body {
    radii: [6mm, 6mm, 3mm]
    wallThickness: 1mm
  }
}
```

The first two radii must be equal. Swapping the equatorial and polar radii
to `[3mm, 3mm, 6mm]` makes the prolate version. The wall must be positive
and strictly thinner than the minimum radius of curvature, the smaller
radius squared divided by the larger. Both examples reach that limit at
1.5 mm. Openings, `UpperHalf` and offsets reaching a cusp are rejected.

The outside keeps the exact ellipsoid. The cavity uses a non-rational
cubic spline fitted to the inward offset of the elliptical meridian and
revolved about Z. The fit targets at most 0.0000001 mm positional error,
with a tighter target for thin walls. The compiler rejects a fit exceeding
its subdivision budget and reports the fitted boundary as approximate.

## Modify

`Modify name { ... }` applies features to an existing body: holes, edge finishes,
patterns, [grooves and manual ribs](../../firmament/grooves-and-ribs.md).
`Modify Base {}` with no features is a valid no-op, as long as `Base`
exists.
Use `Pocket<Spherical>` for a recess on a box top or a pattern of
[spherical pockets on a sphere](../../firmament/geometry.md#spherical-pocket-shortcut).

On a single `Extrude`, Modify takes the same features as on a `Compose` body:
holes, slots, patterns and edge finishes. The Extrude builds as
`Compose name { Base name { ... } }`. `Perforation` is for Box and hollow
Cylinder stock; on Extrude and Compose bodies it rejects at its declaration
(use a `Pattern` of holes for a grid of openings).

Angular mold `Draft` is not a V2 `Modify` feature; draft is declared where a
wall is made. Manual `Rib<Rectangular>` accepts its own explicit side `draft`,
and so does `Extrude` (below).

## Extrude to a Plane or a Cylinder

`from:` and `to:` take a height, or a `Plane` of a `Concept Struct`. The walls run up to the plane, so an
end may be cut at any angle:

```firmament
Concept Struct Ends {
  Plane Top { origin: [0mm, 0mm, 200mm]; normal: [1, 0, 1] }
}
Extrude tube { profile: section; from: 0mm; to: Ends.Top }
```

- The Profile may have straight and circular sides. A circular wall ends in an exact ellipse.
- The two ends must not meet inside the Profile, and the plane must not run along the Extrude.
- `Modify` takes holes through its flat sides, and plain through holes along it. Hole centers are measured as if the
  ends were square, so a cut never moves a hole.
- It cannot carry `draft`, `<Hollow>`, edge finishes, or other `Modify` features yet.

An end may also be a construction `Cylinder` of the layout. The walls run up to its near side, as a tube is coped to
fit another:

```firmament
Concept Struct Ends {
  Axis Along { origin: [0mm, 0mm, 200mm]; direction: [0, 1, 0] }
  Cylinder Runner { axis: Along; radius: 25mm }
}
Extrude tube { profile: section; from: 0mm; to: Ends.Runner }
```

- The Profile must lie within the Cylinder, seen along the Extrude.
- Flat walls end in lines, circles and ellipses. A round wall ends in ellipses when the two radii are equal and the axes
  cross, and otherwise in a curve fitted within 1e-7 mm.

## Drafted Extrude

`draft:` on an `Extrude` tilts every side wall by that angle, for a part that
must release from a mold:

```firmament
Model Cover {
  units: mm
  Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [80mm, 50mm]; radius: 6mm }
  Extrude body { profile: outline; from: 0mm; to: 12mm; draft: 2deg }
}
```

- A positive angle narrows the solid toward `to`; a negative one widens it.
- The section at the **neutral plane** is the Profile itself. The neutral plane
  is the Profile's own plane (height 0) unless `neutral:` gives another height,
  such as `neutral: 12mm` to keep the top at the Profile's size.
- The section at any other height is the Profile moved into its material by the
  height above the neutral plane times tan(draft). Hole walls move with the
  material, so a hole opens toward the narrow end, and every wall releases the
  same way.
- Lines become drafted planes and arcs become right cones, all at exactly the
  draft angle. Tangent junctions stay tangent; corners stay sharp.
- An ellipse or a cubic Bézier has no exact drafted wall and is refused. So is a
  draft that closes an arc, a side or a gap in the Profile within the extrusion,
  and a draft of 45° or more.
- A sharp corner where an arc meets another curve is refused: its drafted edge
  is not straight. Make the junction tangent or round it.
- A drafted Extrude with `Modify` holes or slots, or `<Hollow>`, is built as
  the drafted Compose below, and its draft drafts those too. Edge finishes on a
  drafted Extrude are refused.

A [Mold](../../firmament/mold.md) review reads these walls as exact cones and
planes.

## Compose

`Compose name { ... }` builds a body from a Profile-based stack of operations. It
does not reopen a separately declared Box.

| Intent | Operation | Key fields |
| --- | --- | --- |
| Starting stock | `Base` | `profile`, `from`, `to` |
| Added material | `Add` | `profile`, `from`, `to` |
| Raised material | `Boss` | `on: Top` (or `name.Top`, or a `Span<Plane>`), `profile`, `height` |
| Finite recess | `Pocket` | `on`, `profile`, `depth`, optional `minimumFloorThickness` |
| Through cut | `Pocket` with `end: ThroughAll`, or `Remove` with `role: ThroughCut` | `on`, `profile`; no `depth` |
| Capsule slot | `Slot<Capsule>` | `length`, `width`, `direction`, `extent`, `role` |
| Drilled hole | `Hole<Shaft>`, `Hole<Counterbore>`, `Hole<Countersink>` | see below |

`on: Top` resolves to the current top of the material under the feature's
footprint, after the operations before it. If two equally high supports qualify,
the feature is rejected as ambiguous; name one, for example `on: pad.Top`.

A Pocket always leaves a floor. Its required floor comes from
`minimumFloorThickness`, then from an active manufacturing policy, then from a
default, and the build fails when the floor would be thinner. Do not mix `depth`
or a floor requirement with `end: ThroughAll`.

A finite Pocket Profile can have inner loops. The material inside those loops
forms islands joined to the pocket floor. The entire cut must fit inside the
support. A through Pocket rejects inner loops because the cut would detach
the islands. See the [pocket with an island](../../../../fixtures/Canonical/Features/Pocket/pocket-with-an-island.firmament).

A finite, undrafted Pocket on a solid Compose can open from a named underside
with `on: Platform.Bottom`. Its footprint must fit the supporting profile and
clear stock below the mouth. `depth` measures into the part from that bottom.
`face(Recess.Floor)` selects the downward-facing floor for finishing. See the
[mirrored CTC-04 side pockets](../../../../fixtures/Regression/Decompile/ctc-04.firmament).

For a boss whose outside wall is flush with a plate lobe, trace the shared
outer arc from one Concept guide in both profiles. Start the boss at the
plate's top station. See the [same-radius boss fixture](../../../../fixtures/Regression/Boolean/BrepBench/boss-on-a-lobe-of-the-same-radius.firmament).

### Additions and removals

A `Compose` joins every addition and then cuts every removal, in whatever order they are written. An `Add` drawn inside
a `Remove` is cut away with it, and the build warns with `compose-add-lost`. To leave a rib standing in a cavity, draw it
into the cavity's outline, or use a `Rib` in a [hollow body](#hollow-bodies).

A `Feature` can return an `Add` or a `Remove`, with an outline of its own, and a `Pattern` repeats it over points:

```firmament
Feature Post(center: Point2, height: Length, base: Length) -> Add {
  Circle2 outline { center: center; radius: 3mm }
  Profile section { Loop Outer { outline |> TraceLoop } }
  return Add { profile: section; from: base; to: base + height; role: Post }
}
Model Plate {
  units: mm
  Concept Struct Layout { Points<Point2> Sites { Grid { center: [0mm, 0mm]; pitch: [10mm, 10mm]; columns: 3; rows: 2 } } }
  Profile Outline = Rect2 { center: [0mm, 0mm]; size: [60mm, 40mm] }
  Compose Body {
    Base Stock { profile: Outline; from: 0mm; to: 4mm; role: Stock }
    Pattern Posts over Layout.Sites { site => Post(center: site, height: 3mm, base: 4mm) }
  }
  Modify Body { EdgeFinish<Fillet> Roots { where: role Post meets Stock; radius: 0.5mm } }
}
```

The `role` lets one finish round the foot of every post.

### Varying the profile of a Compose addition

Use `topProfile:` on an `Add` when the outline changes between its bottom and
top. The stack uses both sections to build the walls and the connections to
the layers above and below.

```firmament
Model LeaningBlock {
  units: mm
  Profile Plate = Rect2 { center: [0mm, 0mm]; size: [30mm, 30mm] }
  Profile Foot = Rect2 { center: [0mm, 0mm]; size: [10mm, 10mm] }
  Profile Head = Rect2 { center: [0mm, 4mm]; size: [10mm, 10mm] }
  Compose Body {
    Base Stock { profile: Plate; from: 0mm; to: 10mm }
    Add Block { profile: Foot; topProfile: Head; from: 10mm; to: 20mm }
  }
}
```

- Both profiles use the same frame and each has one closed outer loop. At any
  local X through either profile, the material is a single interval along Y.
- Start the traces at corresponding spans and keep their order. Vertices keep
  their local X and move linearly along Y. Corresponding straight edges stay
  parallel and form planar walls. Use the same circular arc in both profiles
  to form a cylindrical wall.
- The interval can touch adjoining layers at its ends. Overlapping operations,
  `draft:`, `roof:`, and hollow Compose are rejected for a varying addition.

### Inclined lower plane on a Compose addition

Use a named Construction Plane in `from` and an exposed operation's
`Bottom` in `to` to add material below a horizontal seat. The XY profile
sets the footprint. Vertical walls run between the seat and the inclined
plane. A circular arc in the footprint stays cylindrical and meets the
inclined face along an exact ellipse.

The [CTC-04 wedges](../../../../fixtures/Regression/Decompile/ctc-04.firmament)
use this operation inside their Compose.

```firmament
Add RightWedge {
    profile: RightWedgeFootprint
    from: WedgeCut
    to: InsetPlatform.Bottom
}
```

Use an undrafted, world-XY Compose and one outer footprint loop with straight
spans and circular arcs. Point the inclined plane's normal toward the seat.
The plane must stay below the seat inside the footprint. A straight span
may land on the seat and become a shared edge. The footprint must fit inside
the exposed seat and clear its existing trims and adjoining faces.

### Starting an addition on a leaning plane

An `Add` can also begin on a Construction Plane and end at a level: `from` names the plane and `to` is a height. This is the
underside of a lug that leans. The plane may lean up to 60 degrees, and the walls may have draft.

```firmament
Add Lug { profile: Ear; from: Underside; to: 40mm; neutral: 40mm; draft: -3deg }
```

The walls that reach the plane must be flat. Leave the Profile's corners sharp and round them with `where: Lug meets Lug`.

### Bosses on a side wall

A `Boss` with `from` grows along a Construction Plane's normal until it reaches a named operation. Draw its Profile in the plane's
own X and Y, at the boss's flat end. The wall behind it may lean.

```firmament
Model PadOnACasting {
  units: mm
  Concept Struct Ends { Right: Plane { origin: [62mm, 0mm, 20mm]; normal: [-1, 0, 0]; up: [0, 0, 1] } }
  Construction Plane RightEnd { trace: Ends.Right }
  Profile Outline = Rect2 { center: [0mm, 0mm]; size: [100mm, 60mm] }
  Profile Disc = Circle2 { center: [0mm, 0mm]; radius: 10mm }
  Compose Part {
    Base Stock { profile: Outline; from: 0mm; to: 40mm; draft: 4deg }
    Boss Pad { from: RightEnd; to: Stock; profile: Disc; draft: 3deg }
  }
  Modify Part {
    EdgeFinish<Fillet> Foot { where: Pad meets Stock; radius: 2mm }
    Hole<Stepped> Bore { from: RightEnd; center: [0mm, 0mm]; steps: [[12mm, 3mm], [5mm, 20mm], [9mm, Through]] }
  }
}
```

The boss widens toward the body by `draft`, which defaults to 0. Its outline is a circle, an ellipse or a chain of lines and arcs
without sharp corners. The boss, with its foot round, has to stand on one flat face and clear the edges of it.

These bosses are built after the edge finishes, in source order, and holes from a plane come after them. So a hole can start on
the flat end of a boss.

### Cylindrical roof on a Compose addition

Use `roof:` on a rectangular `Add` to form a crossbar with a flat top and two
cylindrical shoulders. Its XY profile sets the footprint. A second profile in
YZ gives the roof section, which runs along X across the footprint.

```firmament
Model CrownedBridge {
  units: mm
  Concept Struct Section on YZ {
    Point2 Center { position: [0mm, 6mm] }
    Point2 Right { position: [3mm, 10mm] }
    Point2 UpperRight { position: [1.4mm, 10.8mm] }
    Point2 UpperLeft { position: [-1.4mm, 10.8mm] }
    Point2 Left { position: [-3mm, 10mm] }
    Arc2 RightCrown { center: Center; from: Right; to: UpperRight }
    Line2 Flat { from: UpperRight; to: UpperLeft }
    Arc2 LeftCrown { center: Center; from: UpperLeft; to: Left }
    Line2 Shoulder { from: Left; to: Right }
  }
  Profile Crown using Section { Loop Outer { RightCrown |> Flat |> LeftCrown |> Shoulder |> Close } }
  Profile Plate = Rect2 { center: [0mm, 0mm]; size: [20mm, 12mm] }
  Profile Bridge = Rect2 { center: [0mm, 0mm]; size: [16mm, 6mm] }
  Profile Hub = Circle2 { center: [0mm, 0mm]; radius: 4mm }
  Profile Tool = Slot2 { center: [7.6mm, 0mm]; length: 3.2mm; width: 0.8mm }
  Compose Body {
    Base Stock { profile: Plate; from: 0mm; to: 5mm }
    Add Crossbar { profile: Bridge; from: 5mm; to: 10mm; roof: Crown }
    Add AxialHub { profile: Hub; from: 5mm; to: 13mm }
    Pocket Relief { on: Crossbar.Top; profile: Tool; depth: 0.4mm }
    Hole<Shaft> Drill { on: +Z; center: Point2(7.4mm, 0mm); diameter: 0.3mm; end: Blind 1mm }
  }
}
```

- The section's bottom line spans the footprint in Y at the `Add`'s `to`
  height. Its two short arcs share a circle with its center below that line.
  The horizontal top joins the arcs across the center of the circle.
- A Compose takes one roof. Its footprint must be an axis-aligned rectangle
  in XY with vertical walls. The roof must clear the next station and may
  meet vertical neighboring walls bounded by lines and circular arcs. An
  overhang, adjacent draft, hollow Compose, or a countersink on the same
  Compose is rejected. A plain roof needs its own shoulder station.
- The crown and hub share trim edges. Their cylindrical supports stay analytic.
  The noncircular intersection edges use bounded polynomial spline trims.
- A finite `Pocket { on: Crossbar.Top; ... }` can cut the milled flat. Keep
  its profile inside the flat's Y strip and its floor above the shoulder.
  The profile may extend across either X end to open the pocket through the
  side. Use line-and-arc profiles for the stack. The bridge stations between
  its base and flat can only carry these pockets. See the
  [CTC-05 bridge pockets](../../../../fixtures/Regression/Decompile/ctc-05-turned-stack.firmament).

### Drafted Compose

`draft:` on a `Compose` drafts the walls of every `Base`, `Add`, `Remove`,
`Boss` and `Pocket`; `draft:` on one operation overrides it for that operation
(`draft: 0deg` keeps its walls vertical):

```firmament
Model DraftedBlock {
  units: mm
  Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [80mm, 50mm]; radius: 6mm }
  Profile pad = RoundedRect2 { center: [-15mm, 0mm]; size: [20mm, 20mm]; radius: 4mm }
  Profile well = RoundedRect2 { center: [18mm, 0mm]; size: [24mm, 18mm]; radius: 3mm }
  Compose body {
    draft: 2deg
    Base stock { profile: outline; from: 0mm; to: 12mm; role: Stock }
    Boss tower { on: Top; profile: pad; height: 8mm }
    Pocket recess { on: Top; profile: well; depth: 6mm }
  }
}
```

- Material operations (`Base`, `Add`, `Boss`) are their Profile at their
  bottom and narrow upward by height × tan(draft). A `Base` takes `neutral:` to
  move that height. Removals (`Pocket`, `Remove`) are their Profile at their
  mouth and narrow downward, so a pocket opens toward +Z. With a positive draft
  every wall releases along +Z.
- Compose draft angles range from −45° to +45°, inclusive. A 45° draft
  gives a one-to-one change in wall offset with height.
- Walls are exact: lines become drafted planes and arcs right cones. Where the
  walls of two operations meet (overlapping bosses), both must be straight, so
  that they meet along a line.
- `Hole<Shaft>`, `Hole<Counterbore>` and `Slot` take the Compose's draft (or
  their own `draft:`) and are cored from their entry: each is its size at its
  mouth and narrows into the part. A counterbore's shaft is its diameter at the
  counterbore's floor.
- Refused, each with a diagnostic:
  - a meeting between the walls of two operations where one wall is curved
    and either is drafted (`compose-draft-curved-junction`): they meet along a
    conic. Two vertical walls (`draft: 0deg`) meet along a vertical line
    whatever their shapes, so a vertical rib joins a vertical standoff;
  - walls that meet or part within the height of a slab, such as a pocket that
    reaches the outer wall as both tilt (`compose-draft-walls-cross`);
  - a Boss wider than the drafted top it stands on (`compose-draft-overhang`). Where everything below leans the other way, as
    in a tray with negative draft, a lug that stands out is no undercut: its underside faces the way the tool leaves;
  - countersinks, recessed side holes, construction-plane holes, and chamfers
    on a drafted Compose (`compose-draft-unsupported`). Fillets build, both on
    a cap's rim and where two operations meet.

A simple through shaft on a drafted side face can cross a single wall where the
entry and exit are parallel planar supports. The side-hole planner checks both
openings and the finite cutting corridor before it builds the hole.

A drafted `Compose<Hollow>` (and `Extrude<Hollow>`) keeps every inner wall
parallel to its outer wall and exactly `wallThickness` from it: each Profile
moves inward by wallThickness ÷ cos(draft) and keeps its draft, and each
closed end moves in by wallThickness. A Boss on the closed top is hollow too,
its cavity rising from the body's. A Pocket in the closed top dents the shell:
the wall under it follows the pocket, `wallThickness` below its floor and
around its sides. A sharp inside corner of a Profile stays sharp, and the wall
there is thicker. Use a negative draft for a part that opens at the top (a
tray), so that it widens toward its opening.

A drafted hollow is refused when a Pocket is too deep to leave a wall under it
(`hollow-pocket-too-deep`), when the wall around a Pocket or Boss would leave
the body's cavity or meet another's (`hollow-feature-too-close`), or when it
has operations other than one `Base` with Bosses and Pockets on its top,
interior Ribs and Standoffs, and what is marked
[`hollow: false`](#solid-parts-of-a-hollow-body).

### Hollow bodies

`Compose<Hollow>` and `Extrude<Hollow>` declare a thin-walled body. The cavity is
built from the exterior's own construction, moved inward by `wallThickness`:

```firmament
Model EnclosureLid {
  units: mm
  Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [100mm, 60mm]; radius: 8mm }
  Profile tower = RoundedRect2 { center: [-25mm, 0mm]; size: [30mm, 30mm]; radius: 6mm }
  Compose<Hollow> body {
    wallThickness: 2mm
    openings: [Bottom]
    Base stock { profile: outline; from: 0mm; to: 20mm; role: Stock }
    Boss tower { on: Top; profile: tower; height: 12mm }
  }
}
```

- Every vertical wall and every closed cap is exactly `wallThickness` thick.
- Profile arcs stay concentric: an outer corner of radius r becomes r − t inside,
  and disappears into a sharp inner corner when r ≤ t. An inside corner of the
  Profile, sharp or rounded, gets an inner round so the wall stays constant.
- Where the section steps between heights (under a Boss, around a Pocket floor),
  the inner corner is sharp, so the wall there is thicker, up to √2·t at a right
  angle.
- `Base`, `Add`, `Remove`, `Boss` and `Pocket` are the exterior and are hollowed
  with it. `Hole` and `Slot` are cut through the finished wall.
- `openings` lists the end caps the cavity runs out through: `[Top]`, `[Bottom]`
  or `[Top, Bottom]` for a tube. Cut other openings with `Modify` features.

For a [tray with a rounded floor](../../../../fixtures/Regression/Shell/BrepBench/l-tray-with-a-rounded-floor.firmament),
give `Compose<Hollow> Body` a single `Base Stock` and `openings: [Top]`.
Round the outside with `on: face(Stock.Bottom); target: Boundary`. The cavity
gets its own round from it, as described [below](#rounds-go-through-the-wall).

The paired rounds require complete tangent loops of lines and circular
arcs, with a positive inner radius. The outside round must leave a
positive radius at every convex corner. An open bottom has no floor
to select. Unmatched rounds still have to clear the opposite wall.

For a sealed spheroid, see [Ellipsoid](#primitives). For open bodies of revolution, see
[`Revolve<Hollow>`](../../firmament/revolve.md#hollow-revolutions).

#### Rounds go through the wall

You round the outside of a hollow body, and the cavity follows, so that the wall stays one thickness:

```firmament
EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm }
EdgeFinish<Fillet> Heel { on: face(Shell.Bottom); target: Boundary; radius: 8mm }
```

With a 3 mm wall, the cavity gets R5 where the wall turns out and along its floor, and R11 where the wall turns in. A round that is no
larger than the wall leaves the cavity sharp where the wall turns out.

- This holds for the rim of the closed end, and for the upright corners of a drafted Base. Without draft, round the corners in the
  Profile, which the cavity follows as well.
- A casting often has one radius inside and out. State it with `inside`: `radius: 25mm; inside: 25mm`.
- A finish that you write on `face(Body.Floor)` replaces the derived one.

#### Solid parts of a hollow body

`hollow: false` on an `Add` or a `Remove` keeps it out of the hollowing: a foot, a lug, or an opening through the wall. The cavity is then
made from the other operations alone.

```firmament
Compose<Hollow> Casting {
  wallThickness: 40mm
  openings: [Top]
  Base Shell { profile: Body; from: -330mm; to: 0mm; neutral: 0mm; draft: -2deg }
  Add Foot { profile: Ring; from: -360mm; to: -330mm; draft: -3deg; hollow: false }
}
```

A drafted hollow body needs this on every `Add` and `Remove`.

#### Interior ribs and standoffs

A `Rib` or `Standoff` inside a `Compose<Hollow>` grows from the cavity's closed
end into the cavity: down from the ceiling of a body open at the bottom, up
from the floor of one open at the top. Its Profile is its footprint, and
`height` how far it reaches into the cavity.

```firmament
Model RibbedEnclosure {
  units: mm
  Profile outline = RoundedRect2 { center: [0mm, 0mm]; size: [100mm, 60mm]; radius: 8mm }
  Profile web = Rect2 { center: [0mm, 0mm]; size: [1.2mm, 58mm] }
  Circle2 bossOuter { center: [30mm, 15mm]; radius: 3.5mm }
  Circle2 bossCore { center: [30mm, 15mm]; radius: 1.25mm }
  Profile post {
    Loop Outer { bossOuter |> TraceLoop }
    Loop Core { bossCore |> TraceLoop }
  }
  Compose<Hollow> body {
    wallThickness: 2mm
    openings: [Bottom]
    Base stock { profile: outline; from: 0mm; to: 20mm; role: Stock }
    Rib stiffener { profile: web; height: 10mm }
    Standoff screw { profile: post; height: 12mm }
  }
}
```

- A footprint that runs into a wall joins it: the rib above spans the cavity
  wall to wall. A footprint that stays clear of the walls stands free.
- An inner loop of the footprint stays open: the standoff's core is part of the
  cavity, for a screw or an insert.
- `draft:` defaults to the Compose's. A drafted feature has its full footprint
  at the closed end and narrows toward the opening, so the core that forms it
  releases toward the opening. Give ribs and standoffs their own, usually
  smaller, draft (`draft: 0.5deg`).
- The cavity's walls are not moved around a rib or standoff, so the material
  where one meets a wall or the closed end is thicker than the wall.
- A [Mold](../../firmament/mold.md#what-is-checked) review holds ribs and
  standoffs to the rib and boss rules: a rib at most 0.6 of the wall at its
  root and three walls tall, a standoff wall at most 0.6 of the wall (0.5 in
  semi-crystalline resins).

The build refuses an interior feature outside the body's outline
(`hollow-interior-outside-body`), one as tall as the cavity is deep
(`hollow-interior-too-tall`), interior features in a body open at both ends
(`hollow-interior-needs-closed-end`), and a `Rib` or `Standoff` in a solid
Compose (`compose-interior-feature-needs-hollow`; on a solid, use
`Rib<Rectangular>` in a `Modify` block).

The build refuses a section narrower than twice the wall
(`hollow-wall-offset-collapse`, naming the band and loop), a Profile with
ellipse or Bézier spans (`hollow-offset-curve-unsupported`), and a body with no
opening, whose sealed inner void the section stack does not build yet.

### Coaxial primitive Compose

A coaxial `Compose` can join positive-radius `Cylinder` and `Frustum` spans without sketches or Boolean union. The first span starts at the local origin along +Z; each later span names the previous span's top support, and their joining radii must match. For example:

```firmament
Model CountersunkFastener {
  units: mm
  Compose body {
    Cylinder shaft { radius: 2.85mm; height: 12.85mm }
    Frustum head { on: shaft.Top; bottomRadius: 2.85mm; topRadius: 6mm; height: 3.15mm }
  }
  Modify body {
    EdgeFinish<Chamfer> tip { on: shaft.Bottom; target: Boundary; distance: 0.5mm }
  }
}
```

This produces exact cylindrical, conical and planar supports. A chamfer on an exposed terminal Cylinder rim removes equal axial and radial distance, giving a 45° lead-in. Its distance must be smaller than both cylinder radius and height. One chamfer per exposed end is admitted. For a reusable Record/Template and assembly seat, see the [fastener library](../../../../fixtures/Regression/CodeNativeAssembly/fastener-library.firmament).

For a finished shape defined by axial spans, put finite `Cylinder`, `Cone`
and `Frustum` guides in a `Concept Struct` and select them with
`Compose Body { region: AnyOf(Layout.Shaft, Layout.Tip) }`. A tapered span
or a spherical cap selects this form. Adjacent spans meet at the same station
and share a disk of positive radius. Different radii at the join leave an
annular shoulder. A cone may terminate the stack at an apex. Its guide axis
runs from its apex toward its base. Close either end with a coaxial spherical
cap using `Below(Layout.Ball, Layout.Join)` or `Above(Layout.Ball, Layout.Join)`.
The clipping plane and the adjacent span must share the same rim.
See the [cylinder and cone](../../../../fixtures/Regression/Chamfer/BrepBench/cylinder-rim-to-point.firmament)
and [two-cap lens](../../../../fixtures/Regression/Chamfer/BrepBench/lens-rim-two-distances.firmament).

For a seat or through bore, name the `axis` in `Compose` and list the `Face`
traces in counterclockwise order in the radius–station section. Each face
names its support with `trace`. On a cylinder, cone, frustum or sphere,
`from` and `to` give signed stations along the Compose axis. On a plane
perpendicular to that axis, they give radii. Adjacent traces must meet and the
section must close without crossings. The axis closes a section whose first and
last endpoints lie on it. See the [conical seat](../../../../fixtures/Regression/Chamfer/BrepBench/ball-in-conical-seat-distance-2-angle-30.firmament)
and [bored ball](../../../../fixtures/Regression/Chamfer/BrepBench/bored-ball-rim-two-distances.firmament).

Both forms materialize one axial shell. Stack operands with overlapping station
intervals or gaps reject. The ordered child-span form shown in the fastener
example requires matching radii and supports its own terminal cylinder finish.

In an ordered axial `Compose`, a Concept `Cylinder`, `Cone`, `Frustum` or
`Sphere` can set `seam: 1.5rad` (degrees are accepted too). The default is
zero. The angle turns the support's parameter origin about the Compose axis.
At a shared ring, distinct origins split the ring into arcs. A junction
`EdgeFinish<Fillet>` with `where: Wall meets Dome` blends two adjacent named
traces and splits its round at those same angles. `Remove<Round>` restores
the sharp ring with the original arc splits.
[Turned dome fixture](../../../../fixtures/Regression/Edit/BrepBench/domed-post-cap-turned-rounds-deleted.firmament)

To mill a side flat on a Concept frustum, select a half-space with
`Compose Body { region: Above(Layout.Taper, Layout.Stop) as Flat }`.
`Below` keeps the opposite side. The plane must be parallel to the frustum
axis and cut only the larger end rim. The wall and flat meet along an exact
hyperbola. Use `Remove<Cut>` on `Body.Flat` to restore the frustum.
[Side flat fixture](../../../../fixtures/Regression/Edit/BrepBench/frustum-flat-deleted.firmament)

## Holes

For a spacer, start with a solid `Cylinder` and drill from `+Z`. The origin
of the flat end is the axis. For example, this leaves a 7 mm radial wall.

```firmament
Model Spacer {
  Units: mm
  Cylinder Body { radius: 10mm height: 20mm }
  Modify Body {
    Hole<Shaft> Bore { on: +Z center: Point2(0mm, 0mm) diameter: 6mm end: ThroughAll }
  }
}
```

Keep the opening inside the cap. This form takes direct holes on the top
of plain stock. Side drilling, hollow stock and combined rim finishes are excluded.

On an Extrude or Compose in an oriented Profile frame, a simple `Hole<Shaft>`
with `on: +Z` and `end: ThroughAll` cuts along the Profile's local extrusion
axis. Center coordinates are in the Profile's own 2D frame. The host and hole
are transformed together; `+Z` does not mean world Z for an XZ or YZ sketch.
See the complete [oriented bracket example](../../../../fixtures/Regression/OrientedComposeHoles/simple-bracket-through-hole.firmament).
For a through hole normal to a planar extrusion side, use a construction-owned
`On: face(bracket.Side("profile:section.Outer.Vertex2_Vertex3"))` selector.
The selected side must resolve uniquely to a planar face with a convex straight
outer boundary and optional circular inner openings. Its frame uses the outward normal and a projected world-axis basis,
with its origin at the lower local bounds. Center coordinates and diameter must
leave at least 0.01 mm of clearance at entry, exit and existing holes. Multiple
holes retain the same support frame and selector. The finite cylinder corridor
must be clear of other faces. `ThroughAll` cuts every wall in its way, such as both walls
of a tube; a recess belongs to the first. `ThroughNext` stops at the first opening. What a hole may
open into is in [crossing holes](#crossing-holes). Ambiguous, noncircular or tangent supports reject. See the complete [bracket mounting-hole example](../../../../fixtures/Regression/OrientedComposeHoles/bracket-foot-hole.firmament).

These side supports also admit `Hole<Counterbore>` and `Hole<Countersink>` with
`End: ThroughAll`. Shaft diameter must be at least 0.02 mm. Outer diameter must
exceed shaft diameter by at least 0.02 mm.
Counterbore depth, or the countersink depth derived from diameter and angle,
must be at least 0.01 mm and leave at least 0.01 mm of shaft before the exit.
See the [multiple-hole bracket](../../../../fixtures/Regression/OrientedComposeHoles/bracket-multiple-face-holes.firmament).

For a blind bore on a planar side, use a plain `Hole<Shaft>` with
`end: Blind(1mm)`. The depth measures the full-diameter shaft. The drill
point adds half the diameter divided by the tangent of half the included
angle (118° by default). On a 3 mm wall a 6 mm drill with a 1 mm shaft
reaches 2.803 mm. Leave at least 0.01 mm of shaft and 0.01 mm of material
behind the tip. The cutter must clear other features along its full travel
and the opposite parallel face must cover the shaft footprint. Recessed
side holes require `ThroughAll`. Flat floors and draft are unsupported on
blind side holes. Hole cuts that disconnect the remaining solid reject.

| Variant | Fields |
| --- | --- |
| `Hole<Shaft>` | `on`, `center`, `diameter`, `end` |
| `Hole<Counterbore>` | adds `counterboreDiameter`, `counterboreDepth` |
| `Hole<Countersink>` | adds `countersinkDiameter`, `countersinkAngle` |

`end` is `ThroughAll` or `Blind <depth>`, for example `end: Blind 10mm`. `ThroughNext` ends in the first opening on the way, from a side or from the top or bottom. On a `Box`,
a hole may go into any of the six faces. A field
from another variant, such as `counterboreDepth` on a Shaft hole, is an error.

On a size-based `Box`, face-local `Hole<Shaft>` patterns may cross along
principal axes when every hole is `ThroughAll` and clears the other stock
faces. In the [cross-drilled plate](../../../../fixtures/Regression/Boolean/BrepBench/plate-cross-drilled-through-its-holes.firmament),
two hole families meet at separate offset junctions with four shared
polynomial trim branches. Parallel holes must remain separated, and each
bore's junctions must face the same side of its wall. The
[cross-drilled cube](../../../../fixtures/Regression/Boolean/BrepBench/cross-drilled-cube.firmament)
uses three orthogonal families of equal-radius holes with separate concurrent
three-way junctions. Each junction keeps exact elliptical arcs shared by
the cylindrical walls.

### Crossing holes

A hole may open into another one, as in a manifold or the body of a valve:

```firmament
Box Body { size: [70mm, 70mm, 90mm] }
Modify Body {
    Hole<Shaft> Way { on: +Z; center: Point2(0mm, 0mm); diameter: 26.6mm; end: ThroughAll }
    Hole<Shaft> Tap { on: +Y; center: Point2(0mm, 45mm); diameter: 15.7mm; end: ThroughNext }
}
```

- `ThroughNext` ends in the first opening on the way. `ThroughAll` goes on through every wall. A `Blind` hole may end in the open
  part of another hole.
- The order in which the holes are written does not matter. The wider hole is cut first, and those with `ThroughNext` last.
- The axes are square to each other. They need not meet, but the narrower hole has to go wholly into the wider one.
- Two holes of one diameter with axes that meet give a tee, with `ThroughNext`. Right through, the second would cut the wall of the first in two,
  which is refused.
- A counterbore or countersink has to be clear of the other hole.
- It works in a `Box`, an `Extrude` and a `Compose`. On a round `Compose`, use `from` with a `Construction Plane` in front of it. The hole then
  goes through the round wall. A sloped flat end can be gone through too.
- Three holes that meet in one place are supported only as in the cross-drilled cube above.
- A refusal says what is in the way, and which hole it belongs to.

A blind `Hole<Shaft>` is a drilled hole. It ends in a 118° drill point, and its
depth is the full-diameter depth, excluding the point, as drawings dimension it.
`termination` changes the end:

| `termination` | End of the hole |
| --- | --- |
| omitted, or `DrillPoint` | 118° drill point |
| `DrillPoint { pointAngle: 135deg }` | drill point with that included angle |
| `Flat` | flat floor (a flat-bottom drill or end mill) |

`termination` applies to blind holes only. Blind counterbores and countersinks
have flat floors; a drill point on them is rejected. On Box stock, the top-face
drill point is built in a plane derived from the box, never from a face
reference.

### Holes from a plane

`from` replaces `on` to drill from a plane instead of a host face. Name an
explicit `Construction Plane` (Box and Compose bodies), or, on a Compose body, a
straight step of a closed Path or a named straight edge of a traced Profile's
outer loop (for example one traced with `as Front`), normally the outline the
body is built from:

```firmament
Hole<Shaft> SideDrill { from: Outline.FrontMiddle; center: Point2(-30mm, -25mm); diameter: 20mm; end: Blind 45mm }
Mirrored Feature SideDrillMirror from SideDrill { across: CenterPlane }
```

`Outline.FrontMiddle` is shorthand for the plane that step sweeps when the Path is
extruded; `Plate.Front` is the same for a Profile edge. It is computed from the Path alone, so it moves when the Path changes
and never refers to a body face. Written out, it is
`Plane { origin: <foot of the sketch origin on the step's line>; normal: <into the material>; up: [0, 0, 1] }`.
`center` is in that plane's frame: v runs along the extrusion (+Z), the hole runs
into the material, and u completes a right-handed frame. For a counter-clockwise
outline, u therefore runs against the step's direction; on a front edge stepped
along +X, u is world −X. The
[CTC-01 reconstruction](../../../../fixtures/Regression/Decompile/ctc-01.firmament)
uses this form.

Rules:

- `end` is `Blind <depth>`, `ShaftDepth(<depth>)` or `TotalDepth(<depth>)`
  (depth including the point). The hole ends in a drill point; `termination:
  Flat` from a plane is rejected.
- The mouth must lie wholly inside one exposed planar face of the body, which must
  coincide with the plane. Coplanar faces separated by notches are told apart by
  their own boundaries.
- On Box stock the plane's axes must be signed world axes. On a Compose body
  the axis-aligned side drill direction is ±X or ±Y. The full-radius tool
  envelope through the point must stay in material, and envelopes of different
  drills must not touch.
- On a varying Compose stack in world XY, the entry still needs a coincident
  planar face. The planner bounds the moving planar walls across the drill's
  height span. It rejects a corridor that it cannot prove clear, changing arcs
  in the section, and drills that overlap a milled crown's varying shoulder interval.
- A Path-step plane needs a straight `Line` step of a closed Path in the XY
  sketch; a Profile-edge plane needs a straight, named outer-loop edge of a
  Profile in the XY sketch.
- On a world-XY Compose body, a `Hole<Shaft>` can drill from an underside
  `Construction Plane` with normal +Z. It uses the same planar clearance
  proof as an inclined drill, checking the exposed faces after the body
  features and finishes have been applied.
- On an inclined Compose face, use an explicit `Construction Plane` with its
  normal pointing into the stock. `Hole<Shaft>` and `Hole<Counterbore>` accept
  a blind drill point. A counterbore must be wider than the shaft and leave a
  positive shaft length below its shoulder. Each stage must have enough
  clearance for its full-radius envelope, including past the drill point.
  The drill may cross a buried junction in the joined stock. The planner rejects
  draft on the hole and any corridor it cannot prove clear of the exposed shell.
  See the [CTC-04 wedge drills](../../../../fixtures/Regression/Decompile/ctc-04.firmament).

`Hole<Stepped>` turns a bore of several diameters right through a wall, from a plane on the flat face that it enters square:

```firmament
Hole<Stepped> Bore { from: RightEnd; center: [0mm, 0mm]; steps: [[120mm, 8mm], [40mm, 49mm], [115mm, Through]] }
```

Each step gives a diameter and a depth from the mouth inward. The last one goes `Through` and can come out of a leaning face. Steps can get
narrower or wider, so one hole can have a seat on either side.

`Hole<Spotface>` cuts a round flat. `from` is the plane of the finished flat, looking into the material, and everything in front of it within
`diameter` goes. The face may lean, and the flat may run out over one straight round beside it.

```firmament
Hole<Spotface> Seat { from: SeatLevel; center: [302mm, 97mm]; diameter: 60mm }
```

Both are made on the finished body of a Compose, after its edge finishes.

In a Compose body, the other three variants are supported on the `+Z` support with
`end: ThroughAll`:

- The entry is found from the material at the hole's centre, so a taller boss
  elsewhere does not lift it. A pocket floor can be an entry only if the whole
  mouth fits on that floor.
- The entry footprint must lie entirely in material, including around pockets and
  slots. Overlapping or tangent entries and breakouts through a wall reject.
- A counterbore or countersink must leave a positive length of plain shaft below
  it. A countersink is an exact cone.
- A top-entry `Hole<Shaft>` on a Compose body also accepts `Blind <depth>`,
  `ShaftDepth(<depth>)`, or `TotalDepth(<depth>)` with a drill point. Its whole
  mouth must fit on one exposed support. The full shaft radius must clear
  material throughout the shaft and point depth and leave material past the tip.
  An axial drill may enter a pocket floor on a milled roof. The tool disk must
  clear the milled strip's sides, and its depth interval must have vertical,
  fixed-profile walls. Drafted or varying sections at other heights are allowed.
  Flat-bottom blind holes use a `Pocket` with a circular Profile.

### Engraving on a planar face

A Compose body can engrave a pinned SVG with `MakerMark` in its `Modify`
block. The construction plane lies on the face and points out of the solid.
`origin` locates SVG coordinate `(0, 0)` in that plane. SVG X follows the
plane's U axis and SVG Y points down, opposite the plane's V axis. One SVG
unit is one millimetre. `depth` runs into the solid.

The [CTC-05 fixture](../../../../fixtures/Regression/Decompile/ctc-05-turned-stack.firmament)
engraves its logo from a sibling SVG. `sha256` pins the UTF-8 SVG with
LF line endings. Paths use absolute `M`, `L`, circular `A`, and `Z`, with one
closed outline per path. The outlines must be disjoint and clear the face's
edges and the solid's other boundaries through the entire engraving depth.

## Named regions

A `Region` names faces of a part, so analyses and PMI can say what a face is for
instead of which face it is. Declare it in the owning Model or Struct.

```firmament
Region Clamp { faces: [Plate.face(-X)] }
Region Ends { faces: [Clamp, Plate.face(+X)] }
Region PinBore { feature: Plate.Pin }
Pmi { Datum A { target: Clamp } }
```

- Use exactly one of `faces` or `feature`. `faces` takes `Body.face(±X)` and the
  other axes, `Body.face(#170)` on an imported body, the wall one profile segment
  made, `Body.Side("profile:Outline.Outer.Right")`, and other Regions. `feature`
  takes a Hole, Slot or Pocket: the faces it made.
- The wall of a circle in a Profile is its curve: for `Circle2 H` in `Loop Eye` of
  `Profile Q` it is `Body.Side("profile:Q.Eye.H_Curve")`. The walls of a Revolve have the same names,
  after the segments of their section.
- The operations of a `Compose` have names for their faces: `Body.face(Cap.Top)`, `Body.face(Cap.Bottom)`, `Body.face(Pocket.Floor)`
  and `Body.face(Stem.Wall)`. The seat under the head of a bolt is the `Top` of the head, less the shank.
- `feature` also takes a Pattern, and then has the walls of all of its holes.
- All faces of one Region belong to one body. Two parts may each use the same Region
  name.
- A Region never changes the geometry or the exported file.
- A PMI `target` accepts a Region with one face or feature. It means the same as
  writing that face there.
- An unknown body or feature, a repeated name, an empty list and a Region that
  contains itself are rejected. A face on a side the body does not have is
  reported by whatever uses the Region, not by the declaration.

The [pin plate with named regions](../../../../fixtures/Canonical/FEA/pin-plate-regions.firmament)
uses them in an [analysis](../../firmament/fea.md#name-the-faces). A part can also
[expose them to an Assembly](assemblies-and-motion.md#exposed-regions).

## Selection values

Use `Selection name = expression` in the owning Model or Struct to name a
keyed shaft hole or one of its topology roles. A hole publishes `.Entry` for the
closed entry loop and `.Wall` for the shaft faces. Select the hole with `match`
when multiple consumers should follow the same choice.

```firmament
Selection bore = match side {
    Left => mounts.left
    Right => mounts.right
}

Modify Plate {
    EdgeFinish<Fillet> EntryRound { target: bore.Entry; radius: 0.5mm }
}
Pmi {
    HoleDiameter BoreDiameter { target: bore.Wall; value: 6mm }
}
```

The [complete keyed bore model](../../../../fixtures/Canonical/Selection/keyed-bore-bundle.firmament)
defines the choice and the Pattern. Changing `side` moves both the rounded
entry and the diameter callout. Reordering the Pattern rows preserves their keys.

- All `match` arms must bind and return the same kind of selection. The chosen
  bundle resolves against the body's construction correspondence.
- Use `AnyOf`, `AllOf`, or `Except` to combine two or more selections of the
  same role kind. `Except` subtracts all later operands from the first.
- A selector fillet requires one closed entry loop and a positive radius. A
  selector `HoleDiameter` requires the shaft wall of one hole, including all
  faces that represent that wall.
- The supported host is a prismatic Compose with keyed `Hole<Shaft>` recipe
  instances. The fillet requires undrafted stock. Use at most one selector
  fillet with this route. Missing keys, incompatible roles, and empty or
  multiple targets at these consumers are rejected.

See [compile-time choices](data-and-choices.md#choices-options-and-match) and
[PMI](../../firmament/pmi.md).

## Edge finishes

`EdgeFinish<Chamfer>` takes `distance`; `EdgeFinish<Fillet>` takes `radius`.

For a pinned `InlineStep` body, `Modify` also admits `target: SingleEdge` with
`on: Stock.Edge("#21")`, or `target: Boundary` with `on: Stock.Face("#153")`.
Use the STEP entity IDs from that source, and see
[edge finishes on imported STEP](../../firmament/imported-feature-recognition.md#edge-finishes-on-imported-step)
for the complete model and eligible geometry.
`kind: Chamfer` and `kind: Fillet` are older spellings; if both a variant and
`kind` are given, they must agree. A bare `Fillet name { ... }` is not an edge
finish.

An edge finish works on the edges around one face. To round the vertical edges
of a plate or block, round the corners of its outline instead; the result is
exact and holes still apply:

```firmament
Model Plate {
  units: mm
  Profile Outline = RoundedRect2 { center: [0mm, 0mm]; size: [50mm, 40mm]; radius: 3mm }
  Extrude Plate { profile: Outline; from: 0mm; to: 8mm }
  Modify Plate {
    Hole<Shaft> Corner { on: +Z; center: Point2(19mm, 14mm); diameter: 5.5mm; end: ThroughAll }
  }
}
```

### Fillets where two operations meet

`where: A meets B` selects the edges where the faces of two Compose operations
meet, and rounds them with one ball:

```text
EdgeFinish<Fillet> HexFoot { where: Hex meets Stock; radius: 5mm }
```

[`hex-boss-foot.firmament`](../../../../fixtures/Regression/JunctionFillet/hex-boss-foot.firmament)
rounds a hexagonal boss's foot this way.

- `A` and `B` name Compose operations (`Base`, `Add`, `Boss`, `Pocket`), or
  `role Name` for every operation with that role (`where: role Pad meets Plate`).
- A face belongs to an operation when it lies on that operation's prism: a cap
  inside its profile at one of its heights, or a side on its outline. An edge is
  selected when one of its faces belongs to `A` but not `B` and the other to `B`
  but not `A`. A wall that two operations share, such as a pad flush with the
  plate's side, selects nothing.
- Straight edges become exact cylinders and circular ones tori. Where two rounded
  edges on one face turn a corner and the edge between their walls stands square
  to that face, as at a boss's foot, they meet in an exact quarter-ellipse mitre.
  A rounded edge may also end on a face standing square to it.
- Where a fillet's floor runs out into a cylindrical wall that stands square to
  the floor and is tangent to the fillet's own wall (a pad's root reaching a
  rounded waist in the plate's outline), the wall is carried down through the
  fillet and cuts it off. The cut is an exact cylinder–cylinder curve; in STEP it
  is written as a B-spline whose distance from that curve is certified below the
  model tolerance.
- A wall split in two on one plane, as where another operation's outline meets
  it, is treated as one face.
- Several `where` finishes on one body are built together, each with its own
  radius, after the body's other construction (holes and another finish
  included). Edges of different radii must not meet.
- A stack with drafted or varying sections uses Compose face ownership to
  select complete feet. A straight cylinder seated on a plane takes a
  toroidal round, including when its rim is split. A footprint on a circular
  planar seat can also round leaning planar walls and one upright circular
  wall. Each strip keeps the same radius. Oblique corners share elliptical
  trims. The upright cylinder's two end trims use tolerance-bounded B-splines.
- An Add clipped by an inclined plane can use `where: Wedge meets Platform`
  to round the root on its planar seat. Where the inclined face lands on the
  seat, it terminates the side rounds and their contact curves on that plane.
  See the [CTC-04 wedges](../../../../fixtures/Regression/Decompile/ctc-04.firmament).
  Each foot must clear the seat, neighboring strips, and other geometry at
  the same height. See the [CTC-05 block and shaft feet](../../../../fixtures/Regression/Decompile/ctc-05-turned-stack.firmament).
- A centered, flat-ended crowned bridge and a coaxial round hub on a common
  flange can use three equal-radius junction fillets. Declare the bridge to
  flange, hub to flange, and bridge to hub junctions. Firmament resolves their
  shared corners together. The planar and circular contacts use analytic
  cylinders, tori, and spheres. The crossed-cylinder contacts use trimmed
  non-rational spline patches fitted to the same rolling radius.
  See the [CTC-05 lower junction](../../../../fixtures/Regression/Decompile/ctc-05-turned-stack.firmament).
- Rejected: `where` on a chamfer; operations that are not on XY along +Z; names
  that are not operations or roles of the Compose body; a junction with no edges;
  a fillet that runs out into a wall other than a square-standing cylinder
  tangent to its own wall, or ends at any other corner of convex and concave
  edges than a mitre; and a radius that does not fit, which is refused with the
  largest that does.

An axial `Compose` with `region: AnyOf(Layout.Ball, Layout.Post)` can also round the junction
of a Concept sphere and finite coaxial cylinder. In `where: Ball meets Post`,
use the guide names without the Concept prefix. The post must start inside the
sphere, be narrower than it, and extend beyond the toroidal round. See the
[ball and post model](../../../../fixtures/Regression/Fillet/BrepBench/ball-and-post.firmament).

What you can select depends on the body:

| Body | Selection |
| --- | --- |
| An unmodified Box | `face: +X`, `-X`, `+Y`, `-Y`, `+Z` or `-Z` with `target: Boundary`: that face's rim |
| An unmodified Cylinder | `face: +Z` with `target: Boundary`: its top rim |
| An extruded Profile | `target: section.Outer` or `Boundary` with `on: Top` or `on: Bottom`: the whole rim |
| One operation of a Compose body | `on: face(Boss.Top)` with `target: Boundary`: the rim of that cap, for a fillet or a chamfer |
| A circular Profile in a Compose body | `target: ring.Outer` with `on: Top`, or `on: Bottom` on a Base: the same rim, named by its profile |
| Any other Profile in a Compose body | `target: profile.Outer` with `on: Top` or `on: Bottom`, within the qualified material history below |
| A `Hole<Shaft>` in a Compose body | `target: Bore.Entry` or `target: Bore.Exit`: the rim of that opening, for a fillet or a chamfer |
| An untouched Box or `Polyhedron<N>` | `target: AllEdges` with a fillet or chamfer |
| A `ConvexHull` or a supported body of plane, cylinder and cone faces | `target: AllEdges` with a fillet |

### Finishing several edges of a Box

Name an edge by the two faces it joins, or a whole face with
`target: Boundary`. All finishes in the `Modify` are built together. For
example, this rounds the rim of the top and both corners of the +X end.

```firmament
EdgeFinish Rim { Face: +Z Target: Boundary Kind: Fillet Radius: 3mm }
EdgeFinish Upper { Face: +X Target: SharedEdgePlusY Kind: Fillet Radius: 3mm }
EdgeFinish Lower { Face: +X Target: SharedEdgeMinusY Kind: Fillet Radius: 3mm }
```

- Two finished edges that share a corner meet in a mitre, and three rounds in
  a piece of a sphere. They need the same kind and size there.
- Edges that share no corner can each have their own radius or distance.
- Refused: three chamfers at one corner; an edge selected twice; a finish that
  uses up a whole edge or face.
- Through holes and their recesses, from any face, must clear the finished
  edges.

### Named Compose cap boundaries

To round all exposed convex edges of a constant-section Compose together,
use `Modify Body { EdgeFinish<Fillet> Skin { target: ConvexEdges; radius: 1mm } }`.
This includes vertical convex corners and cap edges. Reentrant creases
stay sharp. The [expanded L block](../../../../fixtures/Regression/Offset/BrepBench/l-block-grown.firmament)
uses the same distance for the profile outset, the cap displacement and the fillet.

#### Growth past an inside round

For a plate grown farther than its original inside corner radius, the wall
intersection is sharp but part of the original round survives at the cap.
The [L plate](../../../../fixtures/Regression/Offset/BrepBench/l-block-rounded-inside-grown-past-its-round.firmament),
[blind pocket](../../../../fixtures/Regression/Offset/BrepBench/pocketed-block-grown-past-its-corners.firmament)
and [through window](../../../../fixtures/Regression/Offset/BrepBench/windowed-plate-grown-past-its-corners.firmament)
use the shifted, sharp wall profiles and opt into this construction on the finish.

```firmament
Modify Body {
  EdgeFinish<Fillet> Skin {
    target: ConvexEdges
    radius: 5mm
    unsafe: Spindle(4mm)
  }
}
```

The argument to `Spindle` is the radius of the original inside corner.
The finish radius is the growth distance. The two cylindrical rounds
meet along an ellipse until the remaining corner radius reaches zero.
From that point to the cap, the boundary includes a trimmed toroidal
sector ending at a pole. This singular point is why the construction
requires an explicit `unsafe` opt-in.

Use one `ConvexEdges` finish on a constant-section Compose with perpendicular
planar walls. All reentrant mitres take the same source radius. It must be
positive and strictly smaller than the growth distance. The walls must
remain distinct after the profile shift. This operation rejects a body
without a qualifying mitre.

#### Upright corners of one operation

`where:` also takes one operation twice. It selects the corners where that operation's own walls meet, and leaves its rims alone:

```firmament
EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 25mm }
```

On leaning walls this keeps one radius from top to bottom, while `Round` in the Profile gives a cone.

On a drafted Compose, rounds can also follow each other where the corners turn both in and out, or where a lug meets its wall. Round the
upright corners and the rim in separate finishes, in any order: the compiler rounds the upright corners first, and then each rim in one
run. A rim with a sharp upright corner that turns both ways is still refused.

#### Selecting one cap

In a constant-section Compose, resolve the edge selection from an exposed
planar cap. Use `on: face(Recess.Floor)` for a Pocket floor,
`on: face(Body.Floor)` for the [floor of an open tray](#hollow-bodies)
or `on: face(Platform.Bottom)` for the underside of an Add.

```firmament
EdgeFinish<Fillet> FloorRound {
  on: face(Recess.Floor)
  target: Boundary
  radius: 5mm
}
```

`on: Recess.Floor` means the same as `on: face(Recess.Floor)`.

A chamfer takes the same selection with `distance` instead of `radius`. It
works on any rim of straight and circular edges where the cap stands square to
the walls, and in the same `Modify` as fillets that do not touch it. The
[bearing pedestal](../../../../fixtures/Regression/Chamfer/round-boss-rim.firmament)
chamfers a boss rim and rounds its foot:

```firmament
Modify Body {
  EdgeFinish<Fillet> foot { where: plate meets hub; radius: 4mm }
  EdgeFinish<Chamfer> rim { target: ring.Outer; on: Top; distance: 1mm }
}
```

A chamfer needs the same clearance as a fillet of that size. A hole close to
the rim can therefore refuse a chamfer that would only just miss it. The error
gives the largest size that is accepted.

**When a finish uses a face up.** A large enough round leaves nothing of a
narrow face. These build:

- a full round: a rib, slot floor, ring or round boss rounded at half its width;
- a wall shorter than the round, which then runs on to the plane the wall
  stands on;
- a flat between two rounded edges that is too narrow for the ball;
- a short edge of the cap, or a short edge or a slanted wall where a fillet
  ends. No face goes here, so nothing is reported.

A lost face is a warning that names it and the size below which it survives:

```text
Crest (R3) uses up Rib.Top, which survives below 3 mm. To accept this, add mayConsume: [Rib.Top].
```

`mayConsume` lists faces the finish may use up. It is a permission, so a
Template can build one size that uses the face up and another that does not:

```firmament
EdgeFinish<Fillet> Crest { on: Rib.Top; target: Boundary; radius: 3mm; mayConsume: [Rib.Top] }
```

Faces are named `Operation.Top`, `.Bottom`, `.Floor` or `.Wall`. It works on
`where:`, cap and `ConvexEdges` finishes. See the
[full-round rib](../../../../fixtures/Regression/Fillet/full-round-rib.firmament).

It is an error, whatever `mayConsume` says, when a datum, a dimension, a
Region or another finish still refers to the lost face. Use a smaller size, or
refer to a face that remains. A face left less than 0.1 mm wide is a warning
too: keep more of it, or use the size that uses it up exactly.

A round larger than half the width of what it rounds is refused, since no ball
of that size touches both sides. A wall shorter than the round is also refused
where the material ends below it, as on the rim of a thin plate.

The cap must resolve to one face. `Boundary` selects its outer loop. A
compatible pocket floor round uses cylinders at straight walls and tori at
circular walls. If a concave round equals the radius of a circular wall corner
with tangent continuations and a sweep below 180°, the floor contact reduces
to one vertex and the fillet there is spherical. Hidden or ambiguous caps are rejected. These finishes can be planned together with junction
fillets, subject to the same shared-edge and clearance rules.
See the [CTC-04 plate](../../../../fixtures/Regression/Decompile/ctc-04.firmament).

An exposed underside cut from a `Remove` can use `face(Cut.Top)` for its
ceiling. Set `target: ToolProfile.Outer` on a named cap to select only the
rim edges that meet walls from that single-loop profile. This lets an open
notch's ceiling blend stop at the entry face and lets the stock rim follow
the stock profile around the notch. See the [CTC-04 center slot](../../../../fixtures/Regression/Decompile/ctc-04.firmament).

To chamfer the opening of a finite Compose pocket, select its mouth.

```firmament
EdgeFinish<Chamfer> RightSideMouth {
  on: face(RightSideRecess.Mouth)
  target: Boundary
  distance: 5mm
}
```

`Boundary` selects that pocket's inner loop on the entry face. The distance
sets both the setback on the cap and the depth down the wall. The profile
must resolve to one exposed convex rim with tangent line and circular arc
spans and uninterrupted walls square to the entry face. The wider opening
must clear other boundaries, and the cut must leave room before any floor
blend. See the [mirrored side pockets](../../../../fixtures/Regression/Decompile/ctc-04.firmament).

### Rim and corner limits

The details that trip people up:

- **Multiple finishes.** A Profile or Compose normally takes one finish.
  Prismatic junctions support several `where` fillets together with one other finish.
  A round boss on rectangular XY stock can also take two closed-loop fillets on
  its profile, one on `Top` and one on `Bottom`. The rounds may share a tangent
  circle when their radii sum to the boss height. Overlapping rounds reject.
  See the [paired boss model](../../../../fixtures/Regression/Fillet/BrepBench/boss-s-curve.firmament).
- **Box rim with holes.** One Box top-rim chamfer or fillet can sit with top
  `ThroughAll` holes in the same Modify, if the hole entries stay strictly inside
  the inset top face. Blind and side holes sharing a rim finish are not supported.
  The fillet keeps sharp vertical corners; it is not whole-box rounding.
- **Unequal Box top setbacks.** On an untouched Box, `distance` sets the inset
  across the top face and `sideDistance` sets the drop on each side. Omit
  `sideDistance` to use the same setback on both faces.
- **Smooth Profile rim chamfer.** On an undrafted extrusion, select the entire
  top loop of a [closed ellipse](../../../../fixtures/Regression/Chamfer/BrepBench/elliptic-cylinder-rim.firmament),
  a [tangent-continuous cubic Bézier outline](../../../../fixtures/Regression/Chamfer/BrepBench/spline-boss-rim.firmament),
  or an [elliptic hole](../../../../fixtures/Regression/Chamfer/BrepBench/elliptic-hole-rim.firmament)
  inside a straight-sided convex outer loop. The same distance sets the drop
  and the planar normal offset, inward on stock and outward around a hole.
  The bevel and its shared rails use fitted splines.
- **Variable setbacks.** Use a [ruled SectionChain](../../firmament/section-chains.md#firmament-authoring)
  when corresponding sections define the shape. For a semicircular rim with
  nonplanar rails, use a [ruled Sculpting Blend](../../firmament/sculpting.md#ruled-semicircular-blend).
- **Axial transitions.** Build spherical caps, sectors, seats and flared bores
  from their finished supports using [coaxial Compose](#coaxial-primitive-compose).
- **Waisted through bore.** `Except(Layout.Plate, Bore(Layout.Waist))` uses the
  inner branch of a Concept ring torus to cut a rectangular plate. The torus
  axis must be parallel to Z, its tube must reach both caps, and its major
  radius must clear all four sides. See the
  [waisted bore model](../../../../fixtures/Regression/Fillet/BrepBench/hole-waist.firmament).
- **Variable-radius box corner.** Use a
  [ruled Sculpting Blend](../../firmament/sculpting.md#ruled-box-edge-blend).
- **Overhanging post with a through bore.** Compose a Box plate and a coaxially
  bored Cylinder whose base is flush with the plate and whose footprint crosses
  only the plate's +X side. In `Modify`, use `face: Bore` and
  `target: BothBoundaries` to bevel both openings. `distance` sets the radial
  setback and optional `sideDistance` sets the axial setback at each end.
  See the [overhanging post model](../../../../fixtures/Regression/Chamfer/BrepBench/hole-through-post-at-plate-edge.firmament).
- **Cylinder top rim.** A fillet places a circular round between the cap and
  wall. A chamfer places a conical bevel there. The radius or setback must be
  positive, at most the cylinder radius, and smaller than its height. At the
  cylinder radius the cap becomes a hemisphere for a fillet or a cone apex for
  a chamfer. Tiny positive caps below construction tolerance reject.
- **Coaxial stock chamfer.** In a coaxial Compose, `on: Stock.Top` or
  `on: Stock.Bottom` selects a terminal cylinder or frustum rim with
  `target: Boundary`. `distance` sets the radial setback on the cap.
  `sideDistance` sets the axial setback on the wall and defaults to `distance`.
- **Round shaft-hole rims.** In an undrafted Compose, use `target: Bore.Entry`
  or `target: Bore.Exit` in an `EdgeFinish<Fillet>` or `EdgeFinish<Chamfer>` on a
  named `Hole<Shaft>`. Several distinct rims can be finished together, but not
  in the same Compose as other edge finishes.
  [Both hole rims](../../../../fixtures/Regression/Edit/BrepBench/hole-both-rim-rounds-deleted.firmament)
- **Whole-stock chamfer.** `EdgeFinish<Chamfer> { target: AllEdges; distance: 2mm;
  corner: Flat }` cuts an extra planar face across each corner. `corner: Miter`
  extends adjacent bevels until they meet. The corner policy is required. Flat
  corners require coplanar inset points, and both policies require every stock
  face and bevel to retain area.
- **Convex hull stock.** Supply 4 to 32 distinct `Point3` corner points spanning
  a volume. Coplanar corners share a face. The
  [square-to-octagon transition](../../../../fixtures/Regression/Loft/BrepBench/square-to-octagon.firmament)
  uses the corners of its two sections to make four triangular and four
  trapezoidal walls. A constant all-edge fillet can round the hull, including
  corners that split into several patches.
- **Compose with holes.** A top-rim chamfer can coexist with pockets and holes as
  long as its corridor does not cross a counterbore shoulder or countersink
  transition. One constant-stock Base with disjoint through round holes also
  supports either cap's fillet or chamfer, including rounded Profile corners.
  This cavity-retaining path currently requires native XY stock, a single outer
  loop and positive clearance between each entry footprint and the rim corridor.
  Blind holes, slots and additional material operations reject in that path.
- **Whole-body rounding.** `target: AllEdges` needs one fillet. On Box and
  Polyhedron stock the radius must be below the stock's inradius. On any other
  body, the body is built without the finish and every edge of the result is
  rounded: each straight edge becomes a cylinder strip, each circular edge (a
  cylinder's rim, a hole's rim, an arc in an extruded profile) a torus, and each
  corner a sphere. Faces may be planes, cylinders and cones. Convex edges are
  rounded off; concave edges (a shoulder, a counterbore's step, a blind hole's
  floor) are filled in with the same radius. Where flat and curved walls meet
  tangentially (a rounded-rectangle extrusion) the strips run on into each
  other. Where one concave edge meets convex ones (the inner corner of an
  L-shaped extrusion) the concave edge is filled first and then rounded over,
  as fillets before rounds. On convex bodies bounded by planes, corners where
  four or more faces meet unevenly open into short strips, as a rolled ball
  would leave them; on curved bodies each corner must join three edges. Not
  supported yet: spline or elliptical edges (common on imported parts and on
  planes cut at an angle through cylinders), corners where two concave edges
  meet a convex one (a boss's foot corner), and faces split in two along one
  plane (some compositions leave a pocketed plate's walls split at the pocket's
  depth); each is refused at the finish, naming the edges, corner or faces
  found. A radius that does not fit, for
  instance one whose ball would reach a nearby hole or a small hole's axis, is
  refused with the largest that does. Assertions measure the rounded body. An
  all-edge chamfer is refused.
- **Size.** A finish must leave a non-collapsing cap. Straight polygon corners
  need not be right angles; tangent line/arc rims and arcs closed by a chord also
  work. `endClearance` is for open chains and rejects on closed loops. A fillet on
  one Top or Bottom edge runs the whole edge when both its corners are square
  outside corners; otherwise set `endClearance` to stop short of them.

The [fillet and chamfer guide](../../firmament/fillet-profiles.md) has
executable examples and explains how the planner chooses a construction.

## Combinations

That a feature exists does not mean every combination with other features is
supported. The [geometry guide](../../firmament/geometry.md) and
[supported features](../supported-features.md) list what combines. An
unsupported combination always rejects with a diagnostic; remaining geometry that
looks plausible is never evidence that everything you asked for was built.

## Regions and imported geometry

`Region` is not a general declaration. It appears in three bounded places:

- **Older mechanical source** has a lowercase
  `region sideHole on face(+X) { cut Cylinder { ... } }` inside `modify`. Use
  `Hole<Shaft>` in new source.
- **Sheet metal** names planar regions, and **FEA** selects `Region:` fields.
  These belong to their domains; see [sheet metal](../../firmament/sheet-metal.md)
  and [FEA](../../firmament/fea.md).
- **Imported STEP revisions.** `Recognize` names a region of an imported body.
  The supported workflow moves or removes one proved, complete, round through-hole
  in an imported part while keeping the rest of the BRep:
  - pin the STEP file with `sha256` (exact bytes) or `textSha256` (UTF-8, LF
    normalized);
  - select the hole by inspected candidate, for example
    `candidate: "through-hole:step-764+765"`. `aetheris imported-features inspect`
    lists candidates, and `plan --as MountHole` writes a complete revision;
  - `Replace ... with Hole<Shaft>` moves it within explicit `within` bounds (one
    box, or `[sourceBounds, destinationBounds]`), and `Remove Source.Name { within: ... }`
    deletes it;
  - `Source.Name.diameter`, `.depth`, `.center`, `.entry`, `.exit` and their
    `.X`/`.Y`/`.Z` components can be used in the edit;
  - source annotations are kept. An edit that contradicts one is refused.
    `releasePmi: ["#270"]` on the `InlineStep` drops that one, and
    `geometryOnly: true` leaves them all out;
  - `OffsetFace` in a `Modify` block moves any flat face along its normal, and
    `MoveFaces` moves several by a vector. Neighbouring walls and rounds follow.
    See [move a face](../../firmament/imported-feature-recognition.md#move-a-face).

  Limits: one move or removal per Model, along X, Y or Z, same size, between
  parallel planar faces. Slots and countersinks cannot be edited. A partial wall
  is never promoted to a complete hole. `importTolerance` controls how imported
  geometry is qualified and has nothing to do with a manufacturing `tol`. See
  [imported through-hole revisions](../../firmament/imported-feature-recognition.md).

Manual rib junctions and their admitted combinations with holes and perimeter
finishes are described in [Grooves and ribs](../../firmament/grooves-and-ribs.md#rib-junctions-and-mixed-features).
