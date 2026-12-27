# Routing a pipe

Third step of the Piping rewrite (WORKPLAN 11c), after [pipe runs](pipe-runs.md). Use and rules:
[find a route](../../../public/firmament/piping.md#find-a-route).

## What differs from the old router

| | `OrthogonalAutoRouter` | `asm route` |
| --- | --- | --- |
| Runs | at every build | when the author asks |
| Leaves | anchors in the IR | named corners in the source, in terms of the ports |
| Obstacles | keep-out boxes, written by hand | the solids of the assembly, other pipes included |
| Bends | checked after the search, which then fails | part of the search |
| Ports | along an axis | any direction |

`--bend`, which the sketch had, is gone. The size and the bend are those of the run that stands along the path, and the clearance
is the one that the assembly requires. A flag could only disagree with them.

## How it works

- The assembly is compiled without the run, and without other paths that do not work yet. Those are named in a note.
- Corners are tried on a grid: the ends, the flat faces that look along an axis moved out by the distance to keep, the box of each
  part, and the middle of round openings.
- A* goes from corner to corner. A leg has to be long enough for the bends at both its ends. What is left is never overestimated,
  so the first route found is the cheapest on the grid.
- A leg or a bend is halved until each piece is proved clear. A distance changes no faster than the point moves, so the distance
  at the middle settles a whole piece. A piece of 0.5 mm that is still in doubt counts as blocked.
- In front of a port the pipe is still leaving its machine. The length of that straight is measured on the solid, and the first
  corner lies beyond it.
- The new source is compiled before it is written. Errors that were there before do not count.
- In an assembly that is used more than once, the obstacles round every occurrence count.

## Checks

- Both pipes of the canonical skid, from bare `from` and `to`. Each then builds with its `Require`; a second run gives the same file;
  the routes still compile after the tank is moved by 150 mm.
- A wall with a round opening: through it at 160 mm, round the whole wall at 70 mm.
- A turned block and a round post are passed at 20 to 21.5 mm where 20 is asked, inside their boxes.
- Slanted port, clamp on the pipe, corners kept outside `--between`, comments, Windows line endings, a path on one line.
- A room with 30 blocks takes 7.7 s from start to end of the command, on two cores.

## Limits

- Legs along the axes only. Ports that are nearly in line get a detour of four elbows where two of 45° would do.
- An opening that is only just wide enough can be missed, because places are rounded to 1 mm (0.1 mm below a diameter of 10 mm).
- One pipe at a time. A pipe that was routed earlier does not make way.
