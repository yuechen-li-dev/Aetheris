# Power header

A ten-way, two-row power header for a circuit board, designed to be easy to mold and easy to review. It is our own design.
It mates with nobody's connector and carries no electrical rating.

- `size.firmament`: what a header of this family is, with the rules a size has to meet.
- `housing.firmament`: the molded housing, its dimensions, and its injection tool.
- `contact.firmament`: one straight pin, used in every place.
- `power-header.firmament`: the assembly.

```text
aetheris build power-header.firmament     # the AP242 assembly
aetheris build housing.firmament          # the housing, its mold review, and the two inserts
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

## Not settled by this model

- The inserts are cut at the part's own size. Shrinkage still has to be added.
- The press fit, the latch and the pegs have not been tested or simulated.
- Fill is a path-length estimate, not a flow simulation. Each pin hole leaves a knit line.
- Diameters and widths across drafted walls carry no tolerance yet, and neither does the pitch of the holes.
