# A tolerance per imported edge

Six of the sixteen single-solid NIST parts could not be edited at an import tolerance of 0.01 mm. Five failed the check before an edit,
and the edited STC-10 failed the check after it. All sixteen can be edited now.

[Public documentation](../../../public/firmament/imported-feature-recognition.md#loose-edges)

## What was wrong

| Part | Cause |
|---|---|
| CTC-04 | Three edges between a sphere and a cylinder lie 0.0506 mm off both. The file declares 0.005 mm. |
| FTC-11 | One edge lies 0.0140 mm off its cylinder. The file declares 0.005 mm. |
| CTC-05 | Eight trims miss their spline surfaces by 0.00001 mm more than the 0.01655 mm that the file declares. |
| FTC-07 | Four edges are up to 0.0346 mm off, well inside the declared 0.127 mm. The edit check compared them with one number for the part. |
| STC-10 | No gap. A hole ends on a wavy ring on a curved face. The ring's direction was guessed, and its two faces then disagreed. |
| CTC-02 | No gap. Trims that meet on the collapsed side of a spline patch were called open. |

## What changed

- **Import.** The gap is measured against the surface first, and the trim is then fitted to that gap. Fitting to the budget would
  have recorded the fit's own error as the source's. An edge may carry what the file declares, 0.01 mm, or one percent of its length up to 0.1 mm.
- **Trims written in the file** that are near or past the requested tolerance are sampled 1025 times and kept at their own gap as well.
  Without this an edited part with a loose edge could not be read back.
- **Edit check.** Each trim is judged by its own allowance. A revised body inherits one only where the same curve still bounds the
  same surface, or where a comparison shows that one vector carried both. Everything new meets the requested tolerance.
- **Loop closure.** Two trims may meet at different parameters when the straight join between them stays on one model point. That
  covers poles, apexes and collapsed spline sides with one rule, and replaces a check of each end by itself.
- **Ring direction.** A loop that runs once round a cylinder is recognised by its turn, not by lying at one height.

## Measured

Every flat face of the five parts was moved inward by 0.5 mm at 0.01 mm, exported and read back. The change of volume was compared with the
volume that the moved faces sweep, which was computed from their boundary curves alone.

| Part | Flat faces | Moved | Read back qualified | Volume agrees within 5% | Volume not computable |
|---|---:|---:|---:|---:|---:|
| CTC-02 | 105 | 67 | 67 | 58 | 9 |
| CTC-04 | 88 | 49 | 49 | 49 | 0 |
| CTC-05 | 62 | 44 | 44 | 44 | 0 |
| FTC-07 | 73 | 43 | 43 | 42 | 1 |
| FTC-11 | 26 | 12 | 12 | 0 | 12 |
| Together | 354 | 215 | 215 | 193 | 22 |

STC-10 moves 59 of 77 faces as before. They had been written and opened earlier, but the file that came back was not qualified, which the
earlier census did not say. Now all 59 are.

No computed volume disagreed. Nearly every refusal is a change of topology. Together with the ten parts of the
[earlier census](imported-face-moves.md), 765 of 1050 flat faces move.

CTC-04's top face, with 33 loops, was also raised by 1 mm through the CLI with its requirements. `aetheris diff` lists the overall
height, the face and the countersinks that it cuts, and 25 requirements as unchanged.

The import of 147 STEP files was compared before and after. No face changed direction, and no file lost its status. Six gained it.
For the four NIST files whose stored export hash changed, the exports differ only in their 2D trims and the accuracy they declare.

## Open

- A vertex that lies further off its curves than the requested tolerance still blocks edits. At 0.001 mm this stops FTC-11.
- CTC-05 is refused at 0.001 mm, because some of its trims were fitted to a wider budget than that.
- A written file states one accuracy for the whole shape. CTC-04 therefore comes out declaring 0.051 mm instead of 0.005 mm.
- The exact boundary volume is not available for FTC-11. Its loops do not join closely enough.
