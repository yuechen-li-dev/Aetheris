# M11e · Tolerance tables in Firmament

[Columnar tables and policy instances](../../../../Aetheris.Kernel.Firmament/Standard/Tolerances.ISO2768.1989.firmament)
supply the values for four classes. They use the same Record, Static Table
and structural Concept checks as the [custom pocket plate](../../../../fixtures/Canonical/PMI/tolerance-policy.firmament).
The compiler matches the nominal dimension to a band after projecting PMI.
The policy cannot change nominal construction.

Rolling selects the newest embedded edition. Only 1989 ships here.
An explicit library pin selects an exact resource and checks the declared
edition. A shop pin checks the declared revision on the selected instance.
It cannot recover a historical copy of a changed shop file.

## Bearing mount

Switching the example's policy to `Standard.Tolerances.ISO2768m` preserved
two individual allowances. The STEP inspector agreed on all 20 limit pairs.
The reference PDF shows 6 ±0.1 mm for pocket depth and 6.5 ±0.2 mm for
counterbore depth. The effects on remaining stock are visible in the review.

| Policy | Pocket floor (mm) | Seat floor (mm) |
| --- | ---: | ---: |
| Fixed Prototype | 7.8–8.2 | 7.3–7.7 |
| ISO2768m, rolling and pinned 1989 | 7.7–8.3 | 7.1–7.9 |
| Custom asymmetric example, revision 3 | 7.8–8.18 | 7.24–7.76 |

All eight adaptive production checks were proven on the pinned native job.
The LinuxCNC output matched the Prototype run byte for byte. Chrome displayed
all 37 inspection assignments and the selected table rows. The WASM runtime
also evaluated two review-only jobs. Their edition and limits agreed and
their pin flags differed. Neither review-only job emitted a program.

## Scope and checks

Numerical references were the [AmesWeb tables](https://amesweb.info/fits-tolerances/iso-2768-linear-dimensions-tolerances.aspx)
and the [DEK chart](https://qualityforum.zeiss.com/migration/images/137_8bb2b6eeb6a9e6554d254c216a890c89.pdf#page=2).
The implemented subset covers linear dimensions, internal pocket radii and
chamfer heights up to 4000 mm within the available class ranges. No angular,
external edge radius or general geometric tolerance is inferred. The example
drawings remain reference-only.

A local check of the bound policies exercised 264 lookups across all classes
and categories, including band endpoints, the next larger floating-point value
and out-of-range cases. Regression tests cover STEP readback, individual
overrides, mismatched contracts, invalid editions, bad ranges and the effect
of asymmetric limits on subtraction.

The `affected --include-slow` lane passed 7,712 tests across 21 projects.
Two drawing tests were skipped.
