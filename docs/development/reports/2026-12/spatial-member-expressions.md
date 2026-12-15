# Spatial member expressions

The mounting plate compiled with `Width` but lost `Design.Bounds` with
`Width + 10mm`. The resolver split the size list on commas and parsed each
component as a literal. A comma inside `Pow(2, 3)` also split the list.

The resolver now keeps the expression tree and uses the shared numeric
evaluator for scalar members, box dimensions, plane vectors, grid counts
and insets. Contract checks and materialization share checked inputs.
The grid checks the 1,024-point expansion limit before allocating points.
The contract-backed box path still refuses toleranced Static inputs.

## Evidence

- The CLI measured the 80 mm template with `Width + 10mm` at 90 × 50 × 8 mm.
  The same change through a checked Static or a forward member gave the
  same volume, 35,546.039862 mm³.
- The [variant fixture](../../../../fixtures/Canonical/Concepts/instance-variant.firmament)
  adds one thickness per side. The tests compared STEP text against literal
  controls at 80 and 90 mm widths with both instance spellings.
- A local variation of [feature-pattern](../../../../fixtures/Canonical/Feature/feature-pattern.firmament)
  used a 100 × 60 × 10 mm box, `Inset(2.5mm * Pow(2, 2))`, `2 + 1`
  columns and `3 - 1` rows. CLI measurements found six Ø6 holes at
  X = −40, 0, 40 and Y = ±20 mm. The volume matched
  `60000 - 6 * pi * 3² * 10` mm³ to within 1e−8 mm³.
- Rejections cover incompatible units, zero divisors, nonpositive sizes,
  unknown inputs, invalid orientation hints, cycles, oversized grids,
  out-of-face insets and non-integer counts.

## Verdict

Passed. `python scripts/test-lane.py affected --include-slow --jobs 2`
ran 7,770 tests across 21 projects with zero failures and zero skips.
