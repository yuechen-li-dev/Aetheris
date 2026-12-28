# Rounds that use faces up

`LocalRounding` trimmed every face back and refused when one had nothing left. It now builds these cases exactly, for
selected edges (`EdgeFinish` on a Compose). "Round every edge" keeps its old refusal.

| Case | What happens | Where |
|---|---|---|
| Full round | The face's trimmed outline has no area. The face goes, the strips on either side share its spine | `Collapses` |
| Riser shorter than the radius | The strip is the one a taller riser would have, cut off by the plane beyond | `Overruns` |
| Flat too narrow for the ball | The flat is taken out, its neighbours are carried on to meet, and that edge is rounded. Done only when the flat's plane does not cut the ball | `LocalRounding.Lands.cs` |
| Short edge of the cap between two mitres | Its strip runs out in a point; the strips beside it mitre from there | `ShortEdges` |
| Strip end past a short edge, or on a slanted plane | One ellipse arc per plane crossed | `SlantEnd` |

Two checks changed with it:

- **Clearance.** The ball reaching a face used to be a refusal. R1.5 on the rim of a 2 mm plate was refused, because the
  ball dips through the bottom. What counts is what the rounding cuts or fills, and that lies within the ball's contacts
  and the edge. A face clear of those is now no obstacle. For curved faces the test is a sphere round them, so it can
  still refuse a near miss.
- **Touching boundaries.** The old check also caught two outlines that only touch. That is now tested exactly between
  lines and arcs on each flat face.

## Diagnostics

Warning for a face used up, silenced by `mayConsume`. Error when the source still refers to it (PMI, Region, another
finish). Warning for a face under 0.1 mm wide, error under 1e-5 mm. After a refusal the exact limit is tried too, so a rib
5 mm wide under R3 says "the largest that fits is 2.5 mm, which uses a face up whole".

A reference is found by name (`Rib.Top`, `face(Rib.Top)`). `face(+Z)` or `Body.Side("…")` on a lost face still fails, with
the unresolved-target message rather than this one. References from another file, such as an assembly, are not seen.

## Checks

- 17 tests in `UsedUpFaceTests`, volumes against closed forms or integrals.
- Random parts against an independent area-inset calculation, two scripts: crests, pocket floors and stock rims; feet on
  plates with cut and slanted corners, and whole convex bodies. In the last runs every part that built was closed and had the right
  volume. The refusals were rounds over half the width, thin rims, and the one below.
- OpenCascade reads 22 of the hand-made cases as valid, at the expected volumes.

## Open

- Refused: a floor contact that lands exactly on a corner of the plate while the riser is also shorter than the radius and
  the end is slanted (one in some 300 random feet).
- Refused: two short cap edges next to each other, between straight mitred strips.
- Refused: flats bounded by arcs; a wall shorter than the round at the edge of the material (the ball would have to roll
  over a sharp edge).
- Fillets on a hole's rim through `SelectorBundleConsumers` do not use faces up yet.
- `BrepCrownedBridgeFillet` is still separate: a round between two cylinders needs a fitted surface. The other one-shape
  builders are gone, see [one-shape fillet builders](one-shape-fillet-builders.md).
