# Regions of any Concept volumes

`region:` took about twenty recognised pairs, each with a planner of its own. A ball on a post built only with a fillet, and only
upright. It now takes boxes, cylinders, cones, frustums, spheres and tori under `AnyOf`, `AllOf`, `Except`, `Above` and `Below`, to
any depth and in any orientation.

## How

Concept volumes are implicit, so this needs no solid-on-solid cutting. `RegionEvaluator`:

1. turns each volume into signed surfaces, and makes equal surfaces one. Flush faces are then the same face, not two close ones;
2. intersects each two surfaces, in closed form where there is one, and otherwise by following the curve;
3. splits each curve where it meets any other surface. The signed values are distances, so an interval that is shorter than the
   distance has no crossing. That makes the search complete;
4. asks the region itself which sides of each surface are boundary, just beside the middle of each piece. Two sides make an edge,
   none makes nothing, and four mean that the solid touches itself there;
5. joins the edges into loops and faces. A round surface is split along planes through its axis only if its faces have no chart, and
   by the fewest planes that work.

Stacks on one axis still go to the meridian planner first: it stays exact for tapers of 1e-4 degrees. Regions with an `EdgeFinish`,
an `Offset`, a paraboloid, a hyperboloid or a coil keep their planners, and so does `unsafe: Pinched`. 19 planners are gone.

## What it uncovered

- `analyze volume` guessed shapes before it integrated, and called some wrong volumes exact: a plain ball cut by a cylinder, a hollow
  box, a cone tip, a body of flat faces with a notch. The guesses are gone, and the integral over the exact boundary is the only
  route. A file whose face loops do not close is refused with the reason.
- The importer read an arc between two vertices less than 0.0005 of the radius apart as a full circle.
- The importer turned over conical faces that go more than half way round, and refused cones with openings.
- Traces on round faces were sampled evenly. They now follow the knots of the curve where even spans do not do. NIST CTC-04 no longer
  needs a declared looseness of 0.009 mm because of it, and it exports as a closed STL for the first time from AP242.
- The mesher had no route for cones or tori with openings, a cone face with its apex as a corner, or a face that touches itself.
  There is one general chart for them now, and faces whose patch does not fit their loops are redone with it.

## Tests

`RegionTemplateTests` sweeps Templates through flush, touching and separate positions, against volumes worked out by hand.
`scripts/region-fuzz.py` writes random regions and compares them with counting points. In the last 180 general seeds: 97 built, 48
were rightly empty or apart, 32 were refused with a reason, and 3 were flagged. One flag was the last wrong volume in `analyze`, fixed since. The
other two were small cylinders whose STL was 5 to 6 % light at the default chord, which the script now allows.

## Left

- A few of the random regions that build cannot be meshed, where curves touch each other in the chart. The error names the face.
- A few are refused with an internal message (`edge-curve-endpoint-mismatch`) where near-tangent contacts are placed inexactly.
- Contacts of high order (a plane that touches a torus along its top circle where a third surface crosses) are refused as too close.
- `EdgeFinish where: A meets B` still wants an upright ball and post.
- A `Pattern` takes any volume, but `Cylinder` takes its axis by name, so a ring of holes needs an Axis for each. A cylinder that is
  placed by a point would close this. That is a question of syntax.
