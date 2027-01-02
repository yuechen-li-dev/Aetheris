# Power header

A ten-way, two-row power header for a circuit board, designed to be easy to mold and easy to review. It is our own design.
It mates with nobody's connector and carries no electrical rating.

- `size.firmament`: what a header of this family is, with the rules a size has to meet.
- `housing.firmament`: the molded housing, its dimensions, and its injection tool.
- `contact.firmament`: one straight pin, used in every place.
- `power-header.firmament`: the assembly.
- `board.firmament`: the piece of circuit board under it.
- `housing.dfm.firmament`: the DFM review with the toolmaker.
- `power-header.drawing.firmament`, `housing.drawing.firmament`, `contact.drawing.firmament`: the drawings, with how each
  requirement is measured and what it is for.

```text
aetheris build power-header.firmament     # the AP242 assembly
aetheris build housing.firmament          # the housing, its mold review, and the two inserts
aetheris drawing generate housing.drawing.firmament
```

To get another size, change `Size`. The ejector pins in the Mold block are placed by hand, so move them with the holes.

## Why it looks like this

| Choice | Reason |
| --- | --- |
| One open shroud, no cells | Cells at this pitch leave walls too thin to fill. Every wall here is 1 mm. |
| 1 degree of draft, alike inside and out | The part releases, and the wall stays one thickness from floor to rim. |
| The latch is a ledge at the rim | The half that forms the outside forms its underside too. No slide, no step in the parting line. |
| Round holes for square pins | Round core pins are cheap to make and replace. The corners of the square pin bite and hold. |
| A boss under each hole | The pin gets 2.5 mm of grip without a thick floor. |
| Two keys off center, two pegs off line | The plug goes in one way, and the housing goes on the board one way. |
| Bosses stop 0.5 mm above the board | Room for solder and for washing. |
| Ejectors on the floor between the holes | The part shrinks onto the core, so that is where it has to be pushed. |

## Why the tolerances are what they are

| Fit | At worst | Left over |
| --- | --- | --- |
| Plug gage in the opening, at the floor | opening 6.46 x 17.06, gage 6.40 x 17.00 | 0.06 |
| Hook under the latch ledge | ledge sticks out 9.6 - 8.9 = 0.7 | 0.7 to hold on |
| Pegs in the board | hole 1.00, peg 0.83 at its root, spacing off by 0.10 | 0.07, for the board's own error |
| Tails in the board | hole 1.12, pin 0.93 across its corners | 0.19 for bent or shifted tails |
| Pin points below the rim | 1.5 - 0.15 | 1.35 |

The wall at the floor is 0.24 mm closer than at the rim in both directions, because each wall leans 1 degree over 7 mm. So a
width is given at the height where the caliper touches. The pitch of the molded holes has no tolerance: it is hard to measure,
and the plug feels the pin tips, so the one camera on the line looks at those. What has no number is scanned against the model
on the first parts from each cavity.

## Not settled by this model

- The inserts are cut at the part's own size. Shrinkage still has to be added.
- The press fit, the latch and the pegs have not been tested or simulated.
- Fill is a path-length estimate, not a flow simulation. Each pin hole leaves a knit line.
- The 15 N push-out force, the 0.3 mm pin position and the flash limits are design values that no part has met yet.
