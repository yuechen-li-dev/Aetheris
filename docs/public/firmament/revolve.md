# Revolve

`Revolve` sweeps one bounded 2D `Profile` around an explicit semantic `Axis` through a bounded angle. Use it when the engineering intent is “take this section and turn it around this axis.” It is a base construction, not public Boolean authoring.

```firmament
Axis MainAxis {
    Origin: [0mm, 0mm, 0mm]
    Direction: [0, 1, 0]
}

Rect2 Section { Center: [15mm, 0mm]; Size: [10mm, 20mm] }
Profile RingSection { Loop Outer { Section |> TraceLoop } }

Revolve Ring {
    Profile: RingSection
    About: MainAxis
    Angle: full
}
```

The axis must preexist, have a finite nonzero direction, and lie in the Profile construction plane. The Profile frame fixes the zero-angle radial direction; partial revolutions do not use a hidden world-axis orientation. Arbitrary 3D axes are supported when they are coplanar with the Profile.

## A semicircular meridian

**Complete file:** this example selects a circular span with named endpoints,
closes it along the axis, and revolves that Profile into a sphere. It uses the
ordinary Mechanical schema; there is no `schema Revolve`.

```firmament
schema Mechanical

Model RevolvedSphere {
  units: mm
  Axis mainAxis { origin: [0mm, 0mm, 0mm]; direction: [0, 1, 0] }
  Point2 south { position: [0mm, -20mm] }
  Point2 north { position: [0mm, 20mm] }
  Point2 center { position: [0mm, 0mm] }
  Concept Circle2 meridian { center: center; radius: 20mm }
  Line2 diameter { from: north; to: south }
  Profile sphereSection {
    meridian from south to north as arc
    |> diameter as axisClosure
    |> Close
  }
  Revolve ball { profile: sphereSection; about: mainAxis; angle: full }
}
```

Pipeline endpoint links prefer `from`/`to`, with `From`/`To` retained as aliases.
See [Writing Firmament](syntax.md) for the distinction from fields such as `from:`.

## Hollow revolutions

`Revolve<Hollow>` turns a solid meridian into a constant-wall shell of
revolution. The meridian closes along the axis; `openings` names the flat end
caps (`Top` is the end farthest along the axis direction) that the cavity runs
out through.

```firmament
Model Bottle {
    units: mm
    Axis spindle { origin: [0mm, 0mm, 0mm]; direction: [0, 0, 1] }
    Concept Struct meridian on XZ {
        Polygon2 section { points: [[0mm, 0mm], [30mm, 0mm], [32mm, 40mm], [14mm, 58mm], [14mm, 75mm], [0mm, 75mm]] }
    }
    Profile outline using meridian { Loop Outer { section |> TraceLoop } }
    Revolve<Hollow> body { profile: outline; about: spindle; angle: full; wallThickness: 1.5mm; openings: [Top] }
}
```

- The wall is exact: every face of revolution has a partner at the wall
  thickness (plane to plane, cylinder to cylinder, cone to a cone of the same
  angle, torus to a torus with the same centre circle).
- Outer meridian corners keep their arcs concentric; inside corners get an
  inner round so the wall stays constant.
- `[Top, Bottom]` makes a sleeve.
- An open end must be a flat cap reached by a straight wall.
- The angle must be `full`.
- A meridian that runs to a point on the axis (a cone tip or a sphere pole) is
  refused (`revolve-shell-apex-unsupported`). So is a closed vessel with no
  opening.

`Cylinder<Hollow>` and `Frustum<Hollow>` are built through this route, and
`RoundedBox<Hollow>` through the hollow section stack.

## Angles

Radians are dimensionless numeric values. Degree literals use `deg`. The lowercase semantic aliases `quarter`, `half`, and `full` mean π/2, π, and 2π. All forms lower through one angle path.

```firmament
Angle: 1.5707963267948966
Angle: 90deg
Angle: quarter
Angle: half
Angle: full
Angle: -90deg
```

The safe domain is `0 < |Angle| <= full`. A negative angle reverses direction. Zero and multiple turns are compile-time errors.

## Holes and bosses

A full Revolve takes holes and round bosses in `Modify`. This is the body of a pipe tee:

```firmament
Revolve Body { profile: Section; about: Middle; angle: full }
Concept Struct frames { Front: Plane { origin: [0mm, 38mm, 0mm]; normal: [0, -1, 0]; up: [0, 0, 1] } }
Construction Plane Outlet { trace: frames.Front }
Modify Body {
    Boss Neck { from: Outlet; center: Point2(0mm, 0mm); diameter: 21.3mm }
    Hole<Shaft> Way { from: Outlet; center: Point2(0mm, 0mm); diameter: 15.76mm; end: ThroughNext }
}
```

- `Hole<Shaft>`, `Hole<Counterbore>` and `Hole<Countersink>` go `on: +Z` or `on: -Z`, or start `from` a construction plane. Their `end` is
  `ThroughAll`, `ThroughNext` or `Blind`. A Pattern works too.
- A `Boss` starts at a construction plane outside the body and grows along the normal of that plane until it meets the wall. It must meet
  one wall all round.
- `Body.face(Neck.Wall)` and `Body.face(Neck.Top)` are the faces of a boss. The revolved walls are named after the segments of the
  section, as `Body.Side("profile:Section.Outer.Vertex4_Vertex5")`.
- A partial turn takes neither.

## Limits

Revolve materializes a standalone base solid from a validated section. A one-sided line/arc Profile may produce exact plane, cylinder, cone, sphere, or torus carriers. Full revolutions use periodic seams. Partial revolutions have stable `Start` and `End` closure faces. Segment descendants use `RevolvedSpan:<segment>` identity in the construction plan.

A single closed section can trace two concentric arcs in opposite directions.
For example, the [inner half of a toroidal wall](../../../fixtures/Regression/Thicken/BrepBench/torus-inner-half.firmament)
traces the outer arc, crosses one end, then returns along the inner arc
with `Reverse`. The direction determines which half of each circle sweeps
the wall and which surface faces the cavity.

For a pointed [open cone](../../../fixtures/Regression/Shell/BrepBench/cone-open-base.firmament),
trace both slopes and close the section along the axis between their tips.
For a [sealed cavity](../../../fixtures/Regression/Shell/BrepBench/rounded-puck-hollowed-past-its-rounds.firmament),
two separated straight runs on the axis divide the exterior from the inner
wall. The axis runs produce no faces. A full turn exports one solid with a void.

A positive turn also accepts one off-axis inner loop for two concentric
circles or a polygon strictly inside a convex polygon. Keep the section on
the positive radius side (+X for a +Z axis on XZ). The
[half pipe](../../../fixtures/Regression/Shell/BrepBench/half-torus-open-ends.firmament)
has an annular face at each end. A full turn of the
[bored frustum](../../../fixtures/Regression/Shell/BrepBench/bored-frustum.firmament)
encloses a separate ring-shaped void.

Profiles that cross the axis are rejected. A semicircle closed by its diameter produces an exact sphere. A full turn also admits a flat-ended, piecewise-linear solid meridian: exactly one straight axis closure, two radial cap segments, and a strictly axially monotone outer chain with positive radii. Its axis closure creates no material face; the radial segments become planar disk caps, and the outer segments become exact cylinders or cones. The [solid fastener meridian](../../../fixtures/Regression/CodeNativeAssembly/solid-fastener-revolve.firmament) is a complete example. Negative full turns produce the same solid.

A full turn of a triangular meridian with one axis closure, one radial base, and one sloping wall produces a pointed cone. A named `Round` at its foot can be [suppressed](../../../fixtures/Regression/Edit/BrepBench/flat-cone-foot-round-deleted.firmament) to restore the conical wall and planar base.

For a full toroidal revolution closed along the axis, split an arc that touches
both poles at a non-axis station. Each resulting span must stay on one side of
the axis. A circle center on the opposite side of the axis from the profile
selects the inner spindle sheet, as in the [lemon](../../../fixtures/Regression/Geometry/BrepBench/lemon.firmament).
A center on the profile's side selects the [outer spindle sheet](../../../fixtures/Regression/Geometry/BrepBench/spindle-torus.firmament).

### Elliptical rim sections

Use a trimmed `Ellipse2` when a rim needs different setbacks on the cap
and the side. The [elliptical rim](../../../fixtures/Regression/Fillet/BrepBench/elliptic-section-cylinder-rim.firmament)
uses one template for a cylindrical pin of radius 5 mm with a round
extending 1 mm across the cap and 3 mm down the wall.

Trace `Rim.Boundary from SideEnd to LidStart` in a Profile. If the preceding
span ends at `SideEnd`, write `Rim.Boundary to LidStart`. The default direction
is counterclockwise in the construction plane. Prefix the guide with
`Reverse` for the clockwise arc. Both endpoints must lie on the ellipse.
The axis lengths are full diameters, so the example uses
`axisLengths: [2 * across, 2 * down]`.

Use a positive full turn. The entire elliptic arc must stay strictly on one
side of the axis. A solid section that closes on the axis uses one straight
axis span, two radial caps and an outer chain of lines and elliptic arcs.
The axis span generates no face. STEP preserves the trimmed ellipse as the
generating curve of a surface of revolution.

### Cubic meridians

An off-axis cubic Bézier meridian supports a positive full turn when its
endpoints and control points all stay on the same side of the axis. The
[squircle-section ring](../../../fixtures/Regression/Geometry/BrepBench/periodic-bspline-ring.firmament)
uses this route.

A single cubic Bézier span can close a full revolution at a smooth pole.
Its end tangent must meet the axis perpendicularly, its off-axis controls must
remain on the same side, and its axial coordinates must progress monotonically
to the rim. Close the profile with an axis segment and a radial base.
The [cubic dome](../../../fixtures/Regression/Spline/BrepBench/revolved-cubic-dome.firmament)
exports an exact STEP surface of revolution and a planar cap.

Axis-touching partial turns and other nested profiles remain unsupported. Flat-ended polygon stacks with one axis closure reject radial shoulders and nonmonotone outer chains. Unsupported cubic Bézier meridians report `firmament-revolve-profile-curve-materialization-not-supported`. Add/Remove composition of Revolve products, multi-turn revolve, skew-axis projection, sheet/surface revolve, Thread, helix and arbitrary Boolean operations are not supported.

For a part naturally described by cylindrical and conical masses, prefer [primitive Compose](../reference/language/solids-and-features.md#coaxial-primitive-compose) and a named edge finish. Revolve is available when an authored meridian is the clearest design description; it is not a requirement for making a shaft or fastener.

Use `aetheris inspect part.firmament --json` to read `sweepRadians`, `sweepDegrees`, authored alias, direction, full/partial classification, axis, and Profile frame.
