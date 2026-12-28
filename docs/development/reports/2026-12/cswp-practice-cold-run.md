# Cold run on SOLIDWORKS practice problems

An informal run to find out what stops a language model that has only Aetheris. The problems are three of Dassault Systemes' practice
sheets that a competitor showed in October: 7.3, 14.6A and 17.3B. The sheets are not in this repository, and the fixtures made from
this run have dimensions of their own. The accepted answer is printed on each sheet. It was known during the run and helped to settle
two readings of the drawings, so nothing here counts as a score.

| Problem | Asked | Accepted | Aetheris | Off |
| --- | --- | --- | --- | --- |
| 7.3 tray of cups | volume | 398 448 mm3 | 398 447.7 | 0.0001 % |
| 14.6A pivot bracket | volume | 294 173 mm3 | 294 153.5 | 0.007 % |
| 17.3B probe assembly | center of mass at collision | 267.6, 775.9, 20.0 mm | not attempted | |

The bracket has no R2 rounds where its rib meets the boss and the plate. Those would run round the full round of the rib, which is no
cylinder, torus or sphere. They are worth less than 0.06 %.

17.3B gives no dimensions. It comes with part files, and without them the number cannot be found by anyone.

## Time

Both drawings were read and checked by hand calculation within 6 minutes. The first build of 7.3 came after 20 minutes and that of
14.6A after 36, nearly all of it spent on the kernel and not on the parts.

## What was missing, and is there now

- A Profile, extruded or turned, as a volume of a region (`RegionSweep`), with `round:` for the rims of its ends.
- `EdgeFinish where: A meets B` at any junction whose round is a cylinder, torus or sphere (`RegionRounds`). It worked on a ball and
  a post only.
- `Grid` for points.
- `Static x: Length = 20mm * Cos(lean)`. A Static could not use a function of another one, and the message blamed the units.
- A Static in any closed shape but `Rect2` and `Polygon2`. `RoundedRect2 { size: [pitch, 30mm] }` was refused as too small.
- An unknown side of a polygon is answered with the sides that it has.

In the evaluator: contacts along lines and circles are located on the surface across them and no longer by looking for a least
distance; tubes of one size that go on in each other or cross have closed forms; contacts away from the boundary no longer refuse a
region; tangent edges next to a third surface are judged from several distances.

## Checks

21 random brackets were compared with a count of points on a 0.1 mm grid. The 18 that built agree within 0.002 %. Three differences
that seemed larger were errors of the count: it drilled the screw holes through the boss, and at 45 degrees its points lie in the
faces. Three were refused: two have a bend that does not fit, and one is a tangent edge that still cannot be judged.

## Open

- Rounds that need a fitted surface, such as a branch on a pipe or a round that runs round another.
- One of the 21 brackets, lean 33 degrees with an inner bend of 27 mm: `region-contact`.
- One step for "move until it hits". The parts for it are there: overlaps in an assembly are an error, a joint takes a `state:`, and
  `asm parts` gives the center of mass. What is missing is the search for the state at first contact.
  An arm that swings into a round post was driven from outside, by halving the angle until the overlap error came: 24.208 degrees in
  19 builds and 28 s, where 24.161 is right. The check reports only overlaps that it has proved, so contact is seen 0.04 mm late.
