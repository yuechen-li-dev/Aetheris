# K6a and K6b · Typed presets and parameter limits

## Mounting plate

Start with [the catalog plate](../../../../fixtures/Canonical/Templates/table-driven-mounting-plate.firmament).
Run `aetheris inspect part.firmament --json` to see the selector, owner,
typed options and effective values under `templateControls`. Use
`aetheris measure part.firmament --json` for the volume and
`aetheris build part.firmament --output part.step` for the solid.

| Configuration | Width × height × thickness (mm) | Measured volume (mm³) |
| --- | --- | ---: |
| Small with thickness override | 40 × 20 × 10 | 8,000 |
| Named Large row | 80 × 30 × 10 | 24,000 |
| Inline `Standard: PlateStandards[Large]` in the derived spec | 80 × 30 × 10 | 24,000 |

Both Large variants exported byte-identical STEP files. A −1 mm override
failed `Positive`. The outline located the strict lower bound at
`Spec.Thickness`. Replacing a nested Record discards its old scalar leaves.

The language edit changes one literal selector in the owning Static. When
the same row appears explicitly in both base and override, the override
owns the latter selection. Tests replay the original source, reject stale
positions and unknown choices, and check the compiled dimensions. A shared
Static affects every consumer. Computed keys stay read-only in the selector.

## Gear family

The [gear fixture](../../../../fixtures/Regression/Reuse/gear-constraints.firmament)
expresses a minimum radial wall at the nominal root. For this family the
maximum bore in mm is `moduleSize * (teeth - 2.5) - 2 * wall`. The family
also declares a separate tooth range of 17 through 80. The root-wall test
alone would allow 16 teeth at a 20 mm bore, outside the supported gear range.

With a 2 mm module and 3 mm wall, CLI inspection accepted the exact ceiling
for each tooth count from 17 through 24 (23 through 37 mm in 2 mm steps).
It refused all eight trials 0.01 mm over, with the correct ceiling and
`fit.rootWall` in each diagnostic. For 18 teeth and a 26 mm bore the
compiler offered independent changes. Both retaining 18 teeth with a 25 mm
bore and retaining the 26 mm bore with 19 teeth built and exported STEP.

The bounds isolate one numeric input at a time while recomputing dependent
defaults. They follow nested Concept checks, conjunctions and affine
arithmetic. An open endpoint stays open and integer advice rounds inward.
A disjunction, a varying denominator or a nonlinear product can still be
checked by the compiler without yielding a range. A suggested limit applies
to the indicated check. Rebuild to check the whole design.

This pass covers source, compiler, language edits and CLI inspection.
Stable geometric references across edits and the Helios configurator are
separate follow-ups. See the [authoring guide](../../../public/firmament/templates.md).

## Qualification

The Release `affected --include-slow --base 86221070` run passed 8,654
tests in 23 projects. A subsequent ownership check exposed the repeated
selector case. After fixing it, 87 focused tests and the final Release
`affected --base 86221070` run passed (8,088 tests in 23 projects).
The latter excludes slow and corpus cases. Both exclude release and
opt-in CNC and sculpting suites. The plate and gear exports were repeated
after the fix.
