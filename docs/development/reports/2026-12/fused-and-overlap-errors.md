# Fused parts, and overlaps as errors

An undeclared overlap between two parts is now an error. Before, only flat convex parts were refused and everything else was a warning. `Fused` can name whole parts, so a casting drawn as several solids has a way to say so.

## What `Fused` between parts does

It says that the parts are one piece. They must meet, they may run into each other by any amount, and the space they share belongs to one of them. The compiler asks for `primary` only when the materials differ, because only then does the answer change anything. The solids are not united: STEP keeps the parts as they were written.

A joint that lets the parts move against each other is refused. That rule did more than expected, see below.

## What the canonical files turned out to be

13 of the 21 files are products, and each finding there was one of three things.

| Kind | Where | What was done |
| --- | --- | --- |
| One piece | Atlas arm castings, guitar neck and body, moulded buttons, brazed lamp pin | Declared `Fused` |
| Would not work | Both Atlas arms: the shoulder and elbow drives turned inside the base and the next arm. The drive shaft of `housing-layout` ran through the floor | New geometry: a side bracket and a yoke, collars that fill the gap, a shorter shaft |
| Drawn carelessly | Guitar strings buried in the nut, rail, saddles and posts; knobs sunk in the carved top; a washer with no hole; inlays under the frets; gears half a tooth out of step; four mechanism samples with parts on top of each other | Moved or resized |

`Fused` could not have hidden the second group, because a joint lies between those parts.

The guitar looks different in two places. The knobs and the selector now stand on the carve and lean with it, and the tuner buttons sit behind the headstock.

One more turned up in a test, outside the canonical files. The lid of the sheet-metal enclosure was sized to clear the body by 1 mm from outer face to outer face, which leaves out the 1.2 mm of sheet. The walls ran 0.2 mm into each other, and the product's own DFM report passed it as 1 mm of clearance. The sizing, the fit and the report now use the lid's inside against the body's outside: the lid is 164.4 mm wide, not 162 mm. The older M6 fixture, kept to show a badly seated lid, is refused.

The 8 files under `Scene/` are furniture and factory cells. They still overlap, in 46 findings. They compile as part of their Scene, with warnings. Compiled alone they are refused.

## Found on the way

- A contact declared in a Subassembly was dropped without a message when that Subassembly was first used inside another one. This held for every kind, and for members placed along lines. Fixed.
- `<Subassembly N = Neck>` in a product tree was ignored, together with everything under it. Any tag other than `Part`, `Assembly` and `Panel` is now refused.
- The overlap error for two gears in a mesh gives the missing angle.
- Not fixed: `aetheris mesh` cannot write an STL of the guitar's carved top (12 orientation conflicts). The display mesh is fine.
