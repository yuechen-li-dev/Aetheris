# Pipe runs, and the end of PipingSystem

Second step of the Piping rewrite (WORKPLAN 11b), after [Path3](path3-tubes-and-wires.md). Syntax and rules:
[pipe runs](../../../public/firmament/piping.md).

## How it works

- `<Assembly Supply = PipeRun<…>>` along a path becomes a group. At parse it holds one `Pipe` and one `Elbow` as prototypes, so
  that modules, materials and appearance are found the way they are for any part. When the path is known, each prototype becomes
  the real pieces, with their frames taken from the exact straights and bends of the path.
- A straight piece carries the record of a member, so the cut list, the ends and the contact checks of structural members apply
  without change. An elbow carries a record of its own (section, angle, radius).
- The welds are ordinary `Welded` contacts, so every joint of a run is measured on the built solids.
- The ends that a contact names moved from the weld to the contact. `Seated` can therefore name them too, for members, bent tubes
  and runs.
- `Clearance` measures from the centreline. Moving along it by 1 mm changes a distance by at most 1 mm, so the search halves the
  path and drops every stretch that cannot come nearer than the best point so far. Between two tubes this is exact to 0.001 mm.
  To any other part it is the distance to its mesh.

## Faults found on the way

- **A path with a 45° bend of less than 1.31 diameters was refused as running into itself.** The straights on either side of one
  bend were compared by the distance between their ends. They lie on opposite sides of the bend and cannot meet. The same holds
  for two bends on one short straight. This also held for bent tubes and wires.
- `Sin` and `Cos` of a Template's own parameter were refused in an Assembly document. They are now left until the Template is applied.
- A Struct along a line or a path could not take a `Static` record as its argument.

## Removed

`PipingSystem`, `schema Piping`, the `Aetheris.Piping` module and package, the `Pipe`, `Elbow90` and `Tee` products, and their
fixtures. The old syntax is refused with a message that names the replacement. The routing search is needed again for 11c: it is
`Aetheris.Kernel.Firmament/Piping/OrthogonalAutoRouter.cs` in commit `0c46b2e4`.

`Standard.Piping.PumpSkid` keeps its name and its four parameters. It is now an Assembly of two machines, a frame and a run that
goes over it, and it also gives a cut list.

## Sizes

Schedule 40 sizes from ½ to 2 inch, compared with published tables of ASME B36.10 outside diameters and walls, and of ASME B16.9
long radius elbows. Larger sizes were left out because their walls could not be checked against the same table.

## Checks

- The 18 pieces of the skid have the volume of the section times the centreline, to 1 mm3 in 978,471.
- The skid's 24 occurrences use 7 definitions; its eight elbows are one.
- Least distances agree with hand calculation: to a flat face, past the outside of an elbow, and between a pipe and a post in an
  assembly that is used twice and turned.
- Crossing runs are refused, by the overlap check and by `Clearance`.
- A run that starts 2 mm away from its machine is refused when the contact is declared.

## Limits

- An assembly in which a part is a Struct without parameters fails with a dictionary error instead of a message. This is older than this
  work, and is not fixed here.
- No routing, flanges, tees, reducers or valves. A path between ports is refused in an assembly with a moving joint.
