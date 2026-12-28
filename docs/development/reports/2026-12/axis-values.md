# An axis is a value

A `Cylinder` could only name an `Axis` declared beside it. A Pattern could therefore repeat balls and boxes but not holes, because its
body had nowhere to declare an axis for each site.

## Syntax

`Axis(point, direction)` is a value and may stand wherever a field takes the name of an axis. The declaration remains, for an axis
that is shared. A direction may be a vector or `+Z` and the like. An axis has a sense: it sets which way stations and turns run.
Owners that need only the line ignore it.

Two things follow without a rule of their own:

- `Pattern Holes over Layout.Sites { site => Cylinder Hole { axis: Axis(site, +Z); ... } }`, and `Set<Axis>` when directions differ;
- `Radial Pattern Bolts { source: Bolt; about: Main; count: 6; angle: full }` in a `Concept Struct`, for spheres, cylinders, cones, frustums and tori about any axis, and boxes by quarter turns.
  The pattern is one operand of a region, as the other form already was.

## How

`AxisValueAuthoring.Lower` turns each value into an `Axis` declared next to the owner, named after the owner and the field. It runs
before symmetry is expanded and again after patterns are, when their elements are known. All readers of axis names thus take the value
with no change. `ConceptVolumePattern` turns the seed's center, corners or axis and copies its other fields as written.

## Fixed on the way

- `Radial Pattern` in a `Modify` deleted the `Axis` it turned about. A `Revolve` about the same axis then failed with
  `axis-not-found`. The axis now stays while anything else names it.
- `about:` could not name an axis of a layout, and its source hole had to spell its center `Point2(...)`. Both are plain now.

## Checks

`AxisValueTests` compares holes, cones, frustums, tori, balls and boxes in rings with volumes worked out by hand. The `bored-hub`
fixture has lost its two hand-placed holes for a ring with a count.

## Not done

Assembly placements take named frames and no axis value. `Linear Pattern` still takes only a round Boss.
