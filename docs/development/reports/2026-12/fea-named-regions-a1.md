# FEA named regions, A1 first half

`Region Name { faces: [...] }` and `Region Name { feature: Body.Hole }` in a Model or Struct, usable as an analysis
condition's `region:` and as a PMI target. `region: Datum(A)` also works.

**How.** `NamedRegionAuthoring` runs in the shared parser after Template and Feature expansion. It resolves each Region to
the selectors an author would otherwise write, blanks the declaration, and replaces PMI targets that name one. The FEA
compiler does the same lookup for conditions. No geometry, export or solver code changed.

**Evidence.**

| Comparison | Result |
| --- | --- |
| Pin plate, slotted strap (Compose), and a cantilever through `Datum(A)`, named against selector form | Every field of the CLI report is identical except the source hash, timings and the added `regionName` |
| Box, Compose with PMI, and an Assembly of Template parts, with and without Regions | STEP files byte-identical |

**Also fixed.** A body declared with `InlineStep Source { ... }` could not select a face by STEP entity in an Analysis; only
the `inlineSTEP("...")` form could. Both now give identical results.

**Not in this half.**
- `expose { Region ... }` and assembly ports, which are the second half.
- A condition on a Region with several faces rejects (`fea-region-multiple-faces`). A `Force` needs its total split by
  area, and a `Fixed` needs one reaction for the set.
- Profile sides such as `Plate.Side("profile:...")`.
- The name appears on conditions, not yet on reactions, applied-load evidence or stress maxima.
- A Region's faces are checked when something uses them. The declaration checks the body and feature names only.

**Lane.** `affected --include-slow --jobs 1`, 22 projects: 21 passed. `Aetheris.Kernel.Firmament.Tests` failed two tests (the
pinned construct list, which now includes `Region`, and a faulty comparison in a new test). After fixing those two test files
the whole project was rerun: 4,588 passed.
