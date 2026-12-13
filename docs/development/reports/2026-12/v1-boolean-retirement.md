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

## Initial checks at `42ae9738`

- `python scripts/test-lane.py affected --include-slow --jobs 2` completed in 224 seconds with zero failed projects. Twenty projects reported 7,529 passes and two skips in Drawing. `Aetheris.FrictionLab.Tests` exited successfully without a test count. This was the affected lane, with the legacy opt-in unset.
- The web client reported 102 tests passing. TypeScript project compilation passed.
- The CLI refused to build `boolean_box_cylinder_hole.firmament` directly and wrote no STEP. After migration the same example built a 7,270-byte STEP. The rejected overlap conversion wrote no output.

## Hole recovery and FrictionLab

The policy still decides which geometry is a recoverable hole. For rectangular stock and a Z-axis bore, the executor now uses the profile-hole emitter for a plain through cut and the prismatic section compiler for blind, counterbored, countersunk, chamfered and stepped cuts. Cylinders with nested depths become adjoining intervals. A conical entry uses the larger circle at the selected face and drafts down to the shaft. The stack carries the bore centre relative to the stock and axial levels in world coordinates.

The conversion rejects mixed entry faces, nonpositive intervals, inconsistent shaft or cone radii and missing side clearance. A translated through tool must span both end faces. Translation previously changed the recognized length as well as the centre. The regression shifts a 14 mm tool by 2 mm in 10 mm stock and rejects a 13.9 mm tool at the same offset.

The placement tests check enclosed, consistently oriented bodies before export and after STEP reimport. The mass estimator must agree with analytic removed volume within 0.1% of the void. The centroid must shift away from the recess. A translated, off-centre stepped hole also checks the radii and heights of all six rings from both entry directions, so a mirrored or recentred bore cannot pass on volume alone.

FrictionLab now exercises the production section executor. Removing the stepped experiment eliminated four direct boolean calls. Removing the generic experiment eliminated three method-group references that a search for calls with parentheses missed. The first opt-in run also exposed seven tests that required successful compilation of V1 subtraction. The typed lowering check now lives beside the execution refusal in `BooleanRetirementTests`. The lab checks geometry and replay agreement directly, without reflection or a V1 execution fixture.

A source search for `BrepBoolean\.(Union|Subtract|Intersect|Execute)\b` found no remaining references outside the implementation and tests. Neither FrictionLab nor the Firmament materializer references `BrepBoolean`, `SafeBooleanComposition` or the `Brep.Boolean` namespace.

### Recovery checks on Windows

- `python scripts/test-lane.py affected --include-slow --jobs 2` and `python scripts/test-lane.py full --no-build --jobs 1` each reported 7,555 passes and zero failures in 21 projects. Both skipped the same two Drawing tests gated by `ExternalPdfRendererFact`. The serial run used the Release build from the affected lane.
- The normal lane includes 24 FrictionLab tests. A separate Release run of `Aetheris.FrictionLab.Tests` with `AETHERIS_RUN_LEGACY_TESTS=1` passed all 368 tests, including those 24. Other legacy suites were not enabled.

## Removing the namespace

All 23 source files under `Aetheris.Kernel.Core/Brep/Boolean` are gone. The Windows Release assembly contained 2,153 type definitions. None belonged to the old namespace or defined `SafeBooleanComposition`, `BrepBoolean*` or `BrepBoundedFillet`. This breaks callers using the old public API, including the construction-history parameter on `BrepBody`.

- STEP insertion previously built a temporary box with a through hole to obtain a cylinder. After the same region and clearance checks, it now adds two rim vertices, two circle edges, a shared seam and one inward-facing cylindrical wall. It recovers trims just for the new coedges and revalidates the solid. This witness still requires two opposed planar Z supports and a single qualified shell.
- The CNC query inspects the two side faces at each vertical edge. At a concave corner each face extends into the outward half-space of the other. An extruded L section and its STEP reimport both locate the sole internal edge at (2, 2). This check supports simple orthogonal prisms. Openings, curved walls and other unsupported forms return an explicit diagnostic.
- The enclosed-void analyzer reads the inner shell IDs. The cylinder-root exception only covered artifacts of a deleted builder. STEP normalization and transforms preserve shell roles without propagating construction history.
- The V1 occupied-cell fillet and internal chamfer, their preflights and the unused subtract validator and recipes were retired. Standalone chamfers and draft still use axis-aligned box recognition. V2 edge finishes and CIR analysis remain separate.
- Tests for the removed builders, composition metadata and V1 execution expectations were retired. Boundary, measurement, STEP and tessellation checks use current constructors, region insertion or [four preserved STEP specimens](../../../../testdata/step242/golden/stock/README.md). The focused run passed 104 Core and eight Geometry tests.

### Canonical replay

The CLI built the same 478 inputs as the earlier [side-breakout replay](hole-route-removal.md#canonical-replay). SHA-256 matched for all 388 main exports and nine additional mold components. The same 90 inputs did not yield standalone STEP. These include existing failures and are excluded from the export count. The six Learn examples matched in separate empty working directories. No canonical hashes were updated.

### Windows validation after deletion

Both `python scripts/test-lane.py affected --include-slow --jobs 2` and `python scripts/test-lane.py full --no-build --jobs 1` passed 7,397 tests across 21 projects. Both skipped the two external PDF renderer tests in Drawing. The serial run reused the Release build from the affected lane.

The net change from the recovery checkpoint was 156 fewer Core cases and two fewer Firmament cases. No test project was dropped. The local checkout also compiles an ignored tessellation diagnostic, which now uses the same direct bore witness as the mesh tests. It accounts for one local pass and is absent in a clean checkout.

Separate builds with `AETHERIS_RUN_LEGACY_TESTS=1` passed all 368 FrictionLab cases and the two updated Firmament migration checks. The rest of the opt-in Firmament suite was outside this run.

## Remaining work

1. Port useful legacy intent and retire obsolete fixtures together with their manifest references and opt-in tests. The normal affected lane excludes suites gated by `AETHERIS_RUN_LEGACY_TESTS`.
2. Repeat the full release lane and canonical STEP replay on the final release revision.
