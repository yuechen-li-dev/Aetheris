# Part drawings that can be inspected

Outcome: success for the header's three drawings. `PartDrawing` is new source, `DrawingPartSheets` the compiler and
`DrawingMeasurement` the tool rules and the reach check. Sheets use the existing drawing model, so PDF, SVG, DXF and PPTX
came with it.

Rules, from the user's shop experience: a tolerance exists to be measured, so it names its method; one camera per line looks
at one dimension; a number is an alias and the record's name is the identity. The smallest tolerance per tool and the reach
check are ours and are estimates. They have not been compared with a real shop.

What it found in the header we had already called done:

- `FloorHeight` ran from the feet to the cavity floor. No tool touches both. It is now `RimDepth`.
- `LatchThickness` ±0.05 was too fine for a caliper. It is ±0.1.
- Widths had no height on walls that lean 1 degree: 0.24 mm between rim and floor.
- The DFM deck asked for a pitch tolerance on the molded holes. Withdrawn for the position of the pin tips.
- The peg holes in the board left 0.02 mm at worst. They are 1.05 mm now.
- `aetheris drawing generate` refused a part with a `Mold` block in its file. A `PartDrawing` leaves the tool out. The
  automatic sheets still refuse it.

Not checked by anyone but us: no toolmaker, inspector or customer has read these drawings.
