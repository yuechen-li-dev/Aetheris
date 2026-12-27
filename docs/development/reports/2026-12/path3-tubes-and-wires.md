# Path3, bent tubes and wires

First step of the Piping rewrite (WORKPLAN 11). A route through space is now ordinary layout geometry, and what goes along it is an
ordinary part. Syntax and rules: [paths](../../../public/firmament/paths.md).

## Why start here

Piping and wire routing each had half of it. Piping had many corners, but only along the axes, between boxes, outside any
Assembly. Wire routing had any angle and real ports, but one corner or one guide line, and a `bind` block for each wire. Probes
of Piping showed:

- Two pipes through each other build. The clearance is reported as 1,000,000,000,000 mm, because pipes are compared only with keep-out boxes.
- `LocalReroute` sets every bend of the route to 50 mm.
- `tee.firmament` makes one straight pipe, and `Flange` is a label.
- `acceptAs` searches again at every build, so an accepted route can still move.
- Ten equal elbows are ten products in STEP, and keep-out boxes are exported as solids.

## How it works

- A path part is a Struct with one `Path3` parameter left out, as a member is a Struct with one `Length` left out. The compiler gives
  it as an argument, so specialization and caching are the usual ones.
- The order is fixed: parts are placed, ports are read, paths are evaluated, parts along them are made. A path moves nothing.
- The path is written in axes of its own (start at the origin, along +Z, first turn toward +X). Tubes bent alike therefore have the
  same argument and are one definition, wherever they lie and whatever their corners are called.
- `Follow` finds its two bends from the circle that touches the line at the end of the stretch. There is one answer and no search.
- The solid is the exact cylinder and torus sweep of WireForm, which now takes a bore.

Removed: `WireRoute`, `bind`, `AssemblyRouteBindings`. The six guitar strings have the same bounds and mesh volume as before, to 1e-6 mm and 1e-3 mm3.

## Fault found on the way

**The overlap check missed a 6 mm cable through the wall of a 12 mm tube.** It spread its samples over the whole box that the two parts
share, which is long for a long tube. It now first looks where a mesh edge of one part goes through the other, and tries there. An
overlap is still reported only with a point proved to lie inside both.

## Checks

- The bend table alone rebuilds the path, for turns out of plane and a Follow.
- A tube's volume over the wire's is the ratio of their sections. Meshes are closed and face outward.
- Moving one machine rebuilds its two shapes of line and reuses the machine.
- A unit used twice, moved and turned, keeps its lines between its own ports.

## Limits

- No path between ports in an assembly with a moving joint.
- Contact between a tube's end and the part at its port is not checked. That comes with the joints of `PipeRun`.
- Two Follows need a Corner between them. Splines are not followed.
- A corner cannot be called `Over`, `On` or another word that the parser takes for a clause.
- The cut length has no allowance for stretch.
