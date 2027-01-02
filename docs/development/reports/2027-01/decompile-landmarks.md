# Decompiling a part into landmarks: first round on CTC-02

Direct editing of imported solids was turning into one special case per change of topology. The other way that engineers work is to
rebuild the part from measurements. This round tests whether the measuring can be taken off the modeler: Aetheris writes landmarks as
Concept Structs, and an LLM models against them. NIST CTC-02 was chosen because it had no rebuild yet. It is a drafted casting with 635 faces.

[Public documentation](../../../public/experimental/decompile.md)

## Result

| | |
|---|---|
| Landmark file for CTC-02 | 635 faces become 11 outlines, 10 hole types, 2 ovals, 3 turned groups and the rounds, in about 380 lines |
| Faces not explained | 0 |
| Model written against it | 27 lines |
| Source area matched within 0.02 mm | 65.9% |
| Dimensions measured by hand | 0 |

On 12 other NIST parts the file is 100 to 272 lines. Two parts are fully explained. The others leave 8 to 29 faces, mostly steps and turned walls.

The cavity was written as the body's outline inset by 40 mm, because the landmarks say so, and lands on the source's cavity.

## Does it survive a change?

- Draft from 2 to 1.5 degrees: rebuilds.
- Body 40 mm longer, with the rear holes moved along: rebuilds.
- Body 40 mm longer, holes forgotten: refused, as it should be. Before this round it built and wrote an invalid STEP file, see below.
- Wall from 40 to 32 mm: **refused**. The floor and belly rounds then use up a short edge between two storeys of the same wall. This is a
  limit of the rounding, not of the design.

## What modeling against it taught

| Friction | Now |
|---|---|
| The body and its ears came out as one outline as well | Outlines made only of other outlines are dropped |
| An equal wall thickness had to be spotted in ugly numbers | `maybe a hollow: ... 40 mm from the walls of Block1` |
| Names clash between Concept Structs, sites cannot be in a placed one, and outlines must run counter-clockwise | The file follows all three rules |
| `analyze compare` reports 608 missing faces and not which | `--against` scores each landmark, under the name that the file uses |
| Flange holes stayed behind when the body grew | `maybe laid out from Block1Outline: 30 of 30 sit 20 mm from its sides` |

## Compiler changes on the way

- A blind hole from the top may be drilled beside leaning walls. Its clearance uses the proof that side holes had already, which now measures a
  slanted wall across its own direction and not by its box.
- `where: Shell meets Shell` selects an operation's own upright corners.
- A round that covers the whole mouth of a hole is refused. It used to build and write a STEP file with a hole outside its face. This
  did not depend on draft and is older than this work.

## What stops CTC-02

In order of the area that is open:

1. Ears that stand out from a wall leaning the other way are refused as undercuts, and their undersides tilt by 5 degrees.
2. Bosses on leaning side walls, two of them elliptical with draft, and the stepped bores through them.
3. Upright and floor rounds together at a corner where an inward and an outward corner meet.
4. Blind holes from below.
5. Two traced polygons in one Profile, which clash on side names. The seal groove needs them.

None of these is a limit of the landmarks. All five are closed in [ctc-02-rebuilt.md](ctc-02-rebuilt.md).

## Open

- PMI is not in the file. Turned parts are not read as one profile.
- There has been no comparison with an LLM that gets only the STEP file and its drawing, so the time saved is an impression and not a measurement.
