# Inches, ranges and measured points

Three conveniences of the source language, and one rule for all of them: they are rewritten in the core language before any compiler reads the source. `FirmamentSourceLowering.Canonical` does it.

| Written | Read by every compiler as |
| --- | --- |
| `0.26in tol +0.005in -0.001in` | `6.604mm tol +0.127mm -0.0254mm` |
| `Template<width: Length within 20mm..3in> Model P {` | the same without the range, and `Require width >= 20mm`, `Require width <= 76.2mm` in the body |
| `plate.BottomLeft + [10mm, 5mm]` | the corner's coordinates from the plate's own center and size, plus the offset |

Nothing is evaluated or solved: each is one local replacement. Unit conversion is decimal, so `3.3cm` is `33mm` and not `32.99999999999999`.

## Why in the text

The first version converted units in the syntax tree only. About 70 files read `mm` themselves, some from slices of the source text. To find out how much that matters, every `mm` in the fixture corpus was rewritten in `cm`, and 1,489 files were built both ways:

- Converted in the syntax tree only, 228 good files were refused and 52 built something else with no message.
- Converted in the text, at the front door, 1,488 agree: 1,000 give the same STEP and 488 the same errors at the same word.

The remaining file is one the rewriting script damaged (`1e-3mm`). The same comparison over every domain's own reader, 1,888 files, agrees except for that file.

`LengthUnitTests` keeps a small version: one fixture from each family of readers, written in cm, has to give the same STEP.

## Positions

The rewritten text is longer, so places in it move. `FirmamentSourceLowering.Authored` takes a place back exactly. It is applied where results leave: the V2 parser, the build entry points, module projections, and the browser runtime's click-to-source. `FirmamentSourceSpelling.Normalize` still never moves text. A host that shows source uses `FirmamentFrontendSchemas.SelectAuthored`; a compiler uses `Select`.

## Unit errors

`FirmamentUnitAdvice` reads source that has already been rejected. It finds a length combined with a plain number, a vector with one unit missing, a unit Firmament does not have, and a size with no unit on a declaration the error names. Its message comes first, at the value. It cannot change what is admitted. It says nothing on any of the 489 rejected fixtures, none of which has such a mistake.

## Limits

- `100cm^3` and `9.81m/s2` are other quantities. Volumes stay in `mm^3`, and another unit is refused.
- There are no fractions: `3/4in` is a division by a length.
- A range belongs to a Template parameter. A `Static` or a Feature parameter has none yet.
- A Compose hole takes a layout point only in the top face, from a layout on XY. Another face has another frame.
- Unit advice covers part source. An assembly reports its own errors without it.

## Also fixed

- Scenes had their own conversion for metres. They now use this one.
- `frontend-shadow --corpus --production` stopped at the first file with a `meets` expression, whose syntax node could not be written as JSON.
