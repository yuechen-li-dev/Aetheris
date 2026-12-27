# Holes that open into other holes

WORKPLAN 11d-2, the first gap that the [feed plumbing](path-fittings.md) showed. Use and rules:
[crossing holes](../../../public/reference/language/solids-and-features.md#crossing-holes).

## What there was

Three separate routes: two crossing through holes that only partly meet, three of one size that meet in a point, and a bore right
through a solid round bar. A smaller hole that goes into a larger one had none, nor had any blind hole in the side of a Box.

## What was built

`BrepBoreCut` cuts one bore into a finished solid. It does not know what the solid is made of.

- It lists where the bore goes through a surface, as pairs of an opening in and an opening out. A flat face gives a circle or an
  ellipse. A round face that is square to the bore gives a certified intersection curve, or two exact half ellipses when both have
  one size.
- No edge may come within 0.01 mm of the bore, as with every other hole. Then every opening is one closed curve inside one face, and the cut is an edit of
  those faces: a loop more on each, and a wall between.
- The seam of a round face is the exception, since it lies wherever the profile started. It is moved to the clear side. Where a
  round wall is made of several faces, the line between two of them is cut and both get a notch.
- Anything else in the way is refused, with the face or the hole that it belongs to.

The old routes stay for what they do. The new one takes over where they refuse, so no part that was built before is built differently.

## The mesher

The solids were right before any of them had a mesh. Four faults came up in `SurfaceMeshIR`:

- A round face that goes all the way round and has an opening had no chart. It is now unrolled with its seam on both sides. One
  without a seam gets a line from rim to rim.
- A countersink in the side of an Extrude could not be exported as STL before either. Its two rims are now joined as rings.
- Openings whose corners lie on one line left a folded triangle, and refining it gave 46,000 triangles with doubled points. That block
  now has 5,500.
- An edge that ended 1e-16 beside a knot of its curve gave two samples in one place.

## Checks

`CrossingHoleTests`, 21 of them. Each volume is compared with an integral that does not use the kernel, to 0.01 mm³, for the solid
and again after STEP. Each has a closed mesh. In a run by hand the difference was below 0.001 mm³ of 389,229.

`affected --include-slow`: 23 projects, 0 failed.

## Limits

- Holes square to each other only.
- A wider hole that is cut into a narrower one with `ThroughNext`, and two of one size right through each other, are refused.
- Three walls in one place only as before.
