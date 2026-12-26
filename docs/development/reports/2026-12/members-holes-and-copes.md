# Members with holes and copes

## What was added

- **Holes in a sloped body.** An Extrude that ends on a Plane takes `Modify` holes: through its flat sides, and along it from end to
  end. A mitred member can therefore be drilled.
- **`cut: Cope`.** One end of a member is shaped to the outside of a round one. It works for round, square and rounded tubes, at any
  angle, off centre, and at both ends.
- **An Extrude may end on a `Cylinder` of a layout**, as it may on a Plane. `cut: Cope` is written in it, so any part can use it:

```firmament
Concept Struct Ends { Axis Along { origin: [0mm, 0mm, 200mm]; direction: [0, 1, 0] } Cylinder Runner { axis: Along; radius: 25mm } }
Extrude Body { profile: S; from: 0mm; to: Ends.Runner }
```

- **`end: ThroughNext`** cuts the first wall only.

## How a cope is made

It is settled like the other cuts, from lines and sections before any part is built, and never moves anything. The coped face is the
round member's own cylinder. Flat walls end in exact lines, circles and ellipses. Round walls of equal radius end in exact
ellipses, with a corner where the two sides meet. Otherwise two cylinders meet in a curve of the fourth order, and that one is
fitted, within 1e-7 mm of both.

A hole along the body is an inner loop of its Profile. A hole through a side is cut into the finished walls. Its centre is
measured as if the ends were square, so a cut never moves a hole.

## Faults found on the way

- **`ThroughAll` from a side cut one wall of a tube and said nothing.** It now cuts every wall in its way, or refuses.
  Bodies with one wall in the way are unchanged.
- **The inner flat walls of a plain tube faced the wrong way in STEP.** This held for any Extrude whose inner loop is traced in the
  same direction as its outer one, so for `SquareTube` and `RectangularTube` of the section library. The volume integral does
  not see it. Files exported before this should be exported again.
- **A hole near a slope was refused** because the slope's bounding box is large. A plane now counts as clear when the drill lies on one
  side of it.
- **The cut list ignored holes** in volume and mass. It now measures the finished body.

## Checks

- Eleven coped ends: eight volumes agree with a brute-force integral to its own error, about 1 part in 100,000. Ten were meshed, and all
  ten meshes are closed and face outward. The eleventh, a round narrower than the tube, is refused.
- Two walls, one wall, two holes in a mitred tube: exact to 1e-3 mm3.
- The handrail: four coped joints touch, none overlaps, and its two posts are one shape in the cut list.

## Limits

- Side holes need a flat wall with straight edges: no radial holes in a round tube, and none in a wall that a cope ends in an arc.
- Along a sloped body only plain through holes. No recess, blind hole, slot or edge finish.
- A round member's end is not checked for being long enough to carry the whole cope.
- An end is still cut once, so a tube cannot be coped to two members at a node.
- If a face behind the first wall is a spline, `ThroughAll` refuses when that face may be in the way. The test is coarse.
