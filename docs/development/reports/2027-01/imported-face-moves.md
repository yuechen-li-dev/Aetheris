# Moving faces of imported parts, with their tolerances

Two limits from the [supplier STEP review](supplier-step-gaps.md) are closed. Any flat face of an imported solid can move, and every
edit of an imported solid keeps the source's requirements.

[Public documentation](../../../public/firmament/imported-feature-recognition.md#move-a-face)

## What changed

- **Face moves.** `BrepFaceMove` moves any set of faces by a vector and keeps the topology. Smooth neighbours that are not planes
  go along. Their motion is solved from the contacts: the centre of a round's section keeps its distance from each face it touches,
  also when the round rolls along a curved neighbour. Neighbours are held still first and join the unknowns only when that is
  impossible. `OffsetFace` uses the earlier end-of-part route where it applies and this one everywhere else. `MoveFaces` is new.
- **Intersections.** The moved faces meet their neighbours again through `Geometry/Intersections`. A surface is one signed distance
  and one normal, whatever its family. Two surfaces are followed between two known points along a guide that says which branch is
  meant. Lines, circles and ellipses come back exact. Anything else is traced by splitting a span until its own interior lies on both
  surfaces, and the accepted spans are the result. This takes three rules from the [SSI research](../../proposals/ssi-research.md):
  keep discovery apart from fitting, recheck the output itself, and prefer a low-dimensional route.
- **Complete plane sections** of cones, spheres and tori join the bounded intersector. The section is read off one scalar along the
  profile, whose bounds have closed forms, so an empty answer is proof. Contact, a cut through a cone's apex and a cut beside a
  sphere's pole are named, not guessed at. A window that cuts through a curve is refused.
- **Requirements.** Every edit reports the faces that it changed, and one classification serves all of them. Sizes, distances and
  angles are measured before and after. `releasePmi` drops a single contradicted requirement.
- **Check of the whole solid.** After a move: no boundary of a face crosses another boundary of it, no face runs through another, none is inside out,
  and the clearance holds. What the source already had is not counted against the edit.

`TorusSurface` now squares a slanted reference direction, as the other surfaces do. Its frame was skewed before, and points
computed from it were off the torus.

## Measured

Each flat face of the NIST parts was moved inward by 0.5 mm at an import tolerance of 0.01 mm, and every result was exported and read back.

| Part | Flat faces | Moved |
|---|---:|---:|
| CTC-01 | 56 | 42 |
| CTC-03 | 62 | 58 |
| FTC-06 | 71 | 61 |
| FTC-08 | 81 | 68 |
| FTC-09 | 62 | 48 |
| STC-06 | 71 | 61 |
| STC-07 | 73 | 38 |
| STC-08 | 81 | 67 |
| STC-09 | 62 | 48 |
| STC-10 | 77 | 59 |
| Together | 696 | 550 |

Before this change the end-of-part move was offered on one of 66 end faces. Outside STC-07 and STC-10 nearly every refusal is a real change of topology: a
chamfer that would have to move too, one side of a slot, or an embossed letter smaller than the move. STC-07 also has nine edges
that could not be followed.

Outward moves gave nearly the same counts. There the change of volume was compared with the area that the moved faces swept, from
meshes of both solids. It agreed within 2% of the change on every face but one, and on large faces to about 0.01%. The exception is an
embossed letter on FTC-09 whose area does not grow in proportion to the move. That comparison ran before the last changes to how
corners beside freeform patches are placed. The faces that were run again afterwards still agreed.

CTC-03's large top face, with nine openings and four rounds, moves up 2 mm. The [comparison](../../../public/firmament/compare-revisions.md)
of the two files lists the face, the four rounds and the one released thickness. The other 28 requirements are unchanged.

CTC-02, CTC-04, CTC-05, FTC-07 and FTC-11 do not qualify at 0.01 mm, which is a limit of the import and not of the move. CTC-02
qualifies at 0.02 mm, and five of the seven faces tried there move, with their drafted rounds and freeform corners.

## Open

- A face that vanishes or appears, chamfers that follow their face by themselves, and replacing or rotating a face.
- Trimming a turned section to a window that cuts it, and general surface pairs without a starting point.
- Parts whose trims do not qualify at import. Closed since by [a tolerance per edge](imported-edge-gaps.md).
