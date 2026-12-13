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

## Fixture retirement

The compatibility tree now contains 188 Firmament files. The 151 removed
sources comprised 108 corpus files, 20 examples, 19 early FrictionLab probes
and four NIST reconstruction checkpoints. The existing V2 CTC-01 blockouts
cover the drilled plate and web. A separate concave fillet fixture depended
on an additive root. Its invalid profile check now exercises the reader and
field validator directly.

The [V2 stock fixtures](../../../../fixtures/Regression/Compose/Stock/) group
the useful constructions by the geometry they exercise.

| Intent | Current examples |
| --- | --- |
| Add stock across a boundary or entirely inside it | OverhangingTab, ContainedAdd |
| Open a pocket from either side | OffsetPocket, UndersidePocket |
| Drill or broach rectangular and round stock | CenteredPlate, MixedDrills, BlindFlange, AnnularSleeve, RectangularMortise |
| Cut again across a bore or add a boss after drilling | BroachedBore, EnlargedOpening, BossAfterBore |
| Carry a datum, hole size with tolerance and deburring note into STEP | InspectionPlate |

The automatic conversions include repeated contained additions and a malformed
operation count. These have no separate modeling intent. Earlier invalid and
deferred cases testing V1 operand order, topology or family selection have
also been retired. The CLI migration and refusal tests keep small inputs
local to the tests.

All 14 [FrictionLab cases](../../../../Aetheris.Firmament.FrictionLab/Cases/)
now use V2. The mounting angle checks hole entry and exit on perpendicular
faces. Its foot hole at X = −15 mm has the same volume as the misplaced
trial at X = 7 mm. The shaft uses the metric thread profile at 1.5 mm pitch.
The metric profile sets groove depth. The V1 placeholder specified 0.8 mm
independently. The loft joins a 40 × 32 mm rectangle to a Ø30 mm circle
over 30 mm.

`StockFixtureTests` checks all 27 STEP round trips. For the 25 stock and
machined parts it checks enclosure, orientation and nominal volume on both
the built and reimported bodies. The fallback estimate uses finer sampling
for periodic faces to hold the same 0.01% relative tolerance. For the thread
and loft it checks spline surfaces and face counts on replay. The runner
writes reports and exports under `artifacts/local/frictionlab/`.

Three V1 boolean STEP goldens remain in use as independent import specimens
for a bore, an underside pocket and a spherical void. Nineteen unused goldens
and eight generated lab exports were removed. The four compatibility
manifests have 84 entries in total. A default test checks the paths and scans
the compatibility tree for parsed V1 boolean operations.

### Windows checks after fixture retirement

- `python scripts/test-lane.py affected --include-slow --jobs 2` passed all
  21 projects in 225 seconds, with 7,424 local passes and two Drawing skips.
  The first run caught the removed concave fillet example in the public guide.
  The corrected guide passed both the link test and the rerun.
- With `AETHERIS_RUN_LEGACY_TESTS=1` and `AETHERIS_RUN_CORPUS_TESTS=1`,
  445 focused Firmament checks passed, including the opt-in classes, retirement
  guard and new STEP regressions. The opt-in FrictionLab suite passed 368 tests.
  These counts overlap the affected lane.
- The CLI built all 27 models. The 14 FrictionLab STEP exports matched the CLI
  text after normalizing line endings. Each contained one closed shell.

## Upgrade check against 2.0.0

The Windows `full --jobs 1` lane on `bfcb57b8` passed 7,424 tests across 21
projects with two Drawing skips. A fresh canonical replay against the
post-Compose baseline matched 388 primary exports and nine extra components.
The same 90 inputs produced no standalone STEP. The six Learn sources built
in clean directories and matched their hashes.

For an independent upgrade check, the published CLI at `91b25f3f` and the
candidate built the same 2.0.0 sources. The sample covers the 2.0.0
`fixtures/Canonical` Firmament files containing `Hole<` or `Compose ` plus
all six lessons. Of 63 inputs, five were modules or non-STEP jobs. The old
lesson 5 assertion stopped the candidate at 10 vertices instead of 12. The
updated lesson built with unchanged volume and surface area.

Both compilers exported the other 57. FreeCAD 1.0.2 accepted every pair.
39 pairs changed at least one face, edge, vertex or closed-shell count.
56 agreed within 0.001 mm³ volume and 0.001 mm² area, with the same solid
count and bounds rounded to five decimal places. Those checks do not prove
face identity.

- In `Features/Holes/blind-hole.firmament` the 8 mm drill now leaves a
  118° point 2.403 mm below the specified 10 mm full-diameter depth. Adding
  `termination: Flat` restored the old volume and area. Call this out in
  the release notes because it affects clearance at the bottom of a hole.
- The Helios keyed mount example with a 0.5 mm fillet on `mounts.left`
  placed the torus at (−15, 0, 7.5) mm before and after reversing the site
  order. Helios save, reopen and viewport selection still need qualification.

### Direct STEP volume discrepancy

The old blind-hole export exposed a winding error. Its top face has an outline
and a circular opening that run in the same direction. The boundary integral
added the disk to the top face, giving 2,450.26548 mm² instead of 2,349.73452 mm².
The cylindrical wall and floor already had the correct signs. The direct
volume was 48,167.55161 mm³, greater than the uncut 48,000 mm³ block.
Pre-Cut 1 `b701e9ac` gave the same result.

`InlineStep` re-exports the imported body. The STEP writer corrects loop
winding and `FirmamentMeasurements` imports that output again. The first
import now gets the same 47,497.34518 mm³ as the round trip and FreeCAD.
`BrepBoundaryVolume.TryFaceTerm` takes the largest planar loop as the outline
and subtracts each opening's area, flux and first moments regardless of
winding. It keeps the outline direction for shell orientation checks.
Periodic surfaces still use their joint loop integral.

The replay verified the SHA-256 of all 115 STEP exports and read them again
with FreeCAD 1.0.2. Both exports of the two-solid assembly were excluded.
The table counts single solids within 0.001 mm³ of FreeCAD. The direct
path calls `Step242Importer.ImportBody(text)` followed immediately by
`BrepMassProperties.TryEvaluateExactVolume`.

| Exporter | Direct before | Direct after | InlineStep after |
| --- | ---: | ---: | ---: |
| Published 2.0.0 | 21/57 | 57/57 | 57/57 |
| Cut 1 candidate `bfcb57b8` | 56/56 | 56/56 | 56/56 |

Maximum direct volume difference was 6.25 × 10⁻⁹ mm³ or less. Evaluating
the boundary integral separately on all 113 solids also matched FreeCAD
within 4.01 × 10⁻¹⁰ mm² in area and 3.50 × 10⁻¹² mm in centroid distance.
The regression in `Step242DerivedFaceOrientationTests` uses the existing
10 × 8 × 6 mm through-hole fixture. Its two caps have different winding
conventions. It checks both caps, shell volume, mass properties and the
re-exported body against the analytic result.

As a separate stress check, the 2.0.0 export of `Patterns/four-hole-pattern.firmament`
was imported with every combination of the eight circular rim directions.
All 256 variants matched the analytic volume, area and centroid (0, 0, 4) mm
of the 80 × 50 × 8 mm plate with four 6 mm through holes within 10⁻⁶ in the
respective units.

## Release follow-up

Repeat the full release lane and canonical STEP replay on the final release revision.
