# V1 boolean retirement checkpoint

The [2.1.0 gate](release-2.1.0-gate.md) still has open work. This checkpoint removes execution of V1 `add`, `subtract` and `intersect`. It keeps V1 parsing available for [source migration](../../../public/reference/language/compatibility.md).

## What changed

- The compatibility compiler reports a single migration diagnostic before validating or executing a retired operation. A caller passing a lowered plan directly to the primitive executor also gets a refusal. Unsupported operations can no longer appear successful by falling forward to an analysis-only body.
- The old executor branches for union, intersection, subtraction and additive-root fillets are gone. The V1 STEP exporter retains explicit PMI and no longer infers hole dimensions from boolean history.
- The CIR materializer uses prismatic sections for box and cylinder cuts. It clips removal to the stock's Z range, extends exactly flush rectangular tool sides into empty space, and rejects disjoint or tangent tools. CIR analysis can still consume typed plans independently of V1 compilation.
- Both document prefixes lost the shared POST `operations/boolean` handler. The web client wrapper and request DTO are gone. The server trim test now imports a drilled V2 plate through STEP.
- Three CLI regressions use traced V2 sections for an inside round, paired web rounds and a chamfer. They retain the radius or topology checks after export. Tracing a circular round does not replace the old curvature-continuous concave fillet capability.

## Migration evidence

On the merged baseline `b701e9ac`, I found 151 parsed files with a retired operation among 339 `.firmament` files in `fixtures/Compatibility/LegacyV1`. I ran the compatibility compiler and the in-process migration command on each of the 151. All 151 produced exactly one retirement diagnostic from the compiler.

| Legacy group | Converted | Refused |
| --- | ---: | ---: |
| Corpus, valid | 6 | 36 |
| Corpus, invalid | 1 | 36 |
| Corpus, deferred | 3 | 26 |
| Examples | 4 | 16 |
| FrictionLab | 4 | 15 |
| Reconstruction | 0 | 4 |
| Total | 18 | 133 |

A conversion means the V2 source compiled and positive, enclosed, consistently oriented bodies survived STEP replay within a relative volume tolerance of 0.0001. This checks the new solid. It cannot establish that every V1 placement, selector, or manufacturing intent survived. The invalid specimen `m13b-invalid-composed-reenter-safe-family` also built on the old compiler. The legacy reader accepted its three actual entries despite an `ops[4]` header. The table counts parsed operations, not a validation of the original serialization.

Of the 19 initial candidates, nine had measurable legacy bodies. Seven matched volume to within 0.00001 cubic millimetres. Two circular cuts differed by less than 0.004% and agreed in surface area and centroid. Six legacy bodies had disconnected coedges and four had no materialized baseline. They cannot serve as numeric oracles.

The nineteenth candidate, `chimera_a_zone_h_partial_overlap`, exposed a disconnected loop where a box slot overlaps a cylindrical bore. STEP replay alone hid the defect. The converter now checks the original body too and refuses this conversion before writing. `BooleanRetirementTests` carries a small reproduction. Fixing the underlying arrangement remains open.

## Checks run

- `python scripts/test-lane.py affected --include-slow --jobs 2` completed in 224 seconds with zero failed projects. Twenty projects reported 7,529 passes and two skips in Drawing. `Aetheris.FrictionLab.Tests` exited successfully without a test count. This was the affected lane, with the legacy opt-in unset.
- The web client reported 102 tests passing. TypeScript project compilation passed.
- The CLI refused to build `boolean_box_cylinder_hole.firmament` directly and wrote no STEP. After migration the same example built a 7,270-byte STEP. The rejected overlap conversion wrote no output.

## Remaining deletion work

1. Port useful legacy intent and retire obsolete fixtures together with their manifest references and opt-in tests. The normal affected lane excludes suites gated by `AETHERIS_RUN_LEGACY_TESTS`.
2. Replace the five direct subtract calls in `HoleRecoveryExecutor`. Blind and counterbore recovery have fallback paths. Countersinks and chamfered entries still use a separate cone route. `AirProfileStackExtrudeAdapter` explicitly defers conical sections.
3. Retire the four direct calls in `SteppedHoleExecutionArchitectureLab`. Audit the remaining type and recipe dependencies in profile-stack emission, bounded finishes, recognition and void analysis before removing `Brep/Boolean`.
4. Repeat the full release lane and canonical STEP replay after the remaining deletions.
