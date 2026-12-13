# Removing the old box-hole routes (gate item 2.16)

## Local qualification after deletion

The Windows Release lane (`python scripts/test-lane.py full`) exited successfully.
20 projects reported 7,515 passes, zero failures and two skips. Firmament contributed
4,202 passes. `Aetheris.FrictionLab.Tests` excludes all C# sources in its project file
and discovered no tests. The two optional PDF tests ran in a separate rerun with
`AETHERIS_TEST_PDFTOPPM` set to the installed renderer. All 16 Drawing tests passed.

This qualifies the V2 migration locally. The V1 boolean bridge and its dependencies
remain in cut 1.

## Hole inspection builds through Compose

`SemanticHoleInspection` serves `aetheris inspect-selections` and the Cadmata hole fixtures. It used to build its body
with `AirHoleSimpleShaftMaterializer`. Now:

- The body and its correspondence come from the production compile (`CompileForMeasurement`).
- The construction-plane checks are unchanged: signed-permutation frame, host interval, mouth footprint and
  end-condition contract. They still give the typed refusals `HoleConstructionPlaneOrientationUnsupported` and
  `HoleMouthMissesHost`.
- Selections name the hole's correspondence source, `hole:<feature>`.

Before this change, every selection on a face-local hole (`semantic-shaft-selection.firmament`) failed with
`SemanticSourceNotFound`. They now resolve.

Results on the four construction-plane and face-local fixtures:

- The contract, the summary and the selection results match the old output.
- `planId` is gone, because the plan it named belongs to the old materializer.
- The `plan` block now reports `HostMaterialInterval`.

## Removing the two V2 dispatch entries

The focused trial went from 41 failures to 13 after single edges, to four after
principal rims, and to zero after side breakouts. All 183 cases passed with the old
`SemanticHole` entry disabled. The dispatcher, its test switch, the single-shaft and
composite materializers, and their private local-frame planners have since been removed.
The construction-plane tests now inspect the workplane, traversal, retained wall, selection
and reimported geometry through the production compiler.

Run the focused check after deletion (206 cases).

```bash
dotnet test Aetheris.Kernel.Firmament.Tests -c Release --filter "FullyQualifiedName~BoxShaftConstructionTests|FullyQualifiedName~LocalFrameHoleBRepPlanTests|FullyQualifiedName~StackedHoleConstructionTests|FullyQualifiedName~BoxSingleEdgeFinishTests|FullyQualifiedName~SingleEdgeFinishTrialTests|FullyQualifiedName~CombinedFilletHoleTests|FullyQualifiedName~CombinedCountersinkTests|FullyQualifiedName~EdgeHoleBreakoutTests|FullyQualifiedName~BoxHoleRouteTests|FullyQualifiedName~FirmamentCompileTimeValueBindingTests|FullyQualifiedName~FirmamentScopedDataBindingTests|FullyQualifiedName~GraphAuthoringPresetsComeFromSchema|FullyQualifiedName~HoleEndConditionsControlTheScheduleAndHiddenLines|FullyQualifiedName~BooleanBoundaryFixturesReimportAndMeshAtStlTolerance"
```

### Side breakouts

On an unfinished Box with a face-local +Z or −Z opening, classify the shaft and the
outer recess separately. If either crosses the boundary, lower the whole group to a
rectangular Base and clipped circular Remove operations in one prismatic section stack.
The source profile of each surviving wall patch identifies its hole. The AP242 shaft
diameter includes all its trimmed patches and excludes recesses and neighbouring shafts.

For a 50 × 30 × 12 mm plate with a 12 mm shaft and 16 mm counterbore, X = 17 mm is
recess tangency and X = 19 mm is shaft tangency. At X = 18 mm the old route failed with
`crosses_outer_boundary_with_outside_vertices`. The new route builds the recess-only
breakout from either end. Reimport tests compare the shoulder station and volume against
two circular segments. Conical breakouts remain unsupported, and a blind cut that would
reach the back face now requires an explicit change to `ThroughAll`.

The CLI built and reimported the X = 18 and X = 22 mm examples as single enclosed
manifolds with 17 and 18 faces respectively. At X = 17 and X = 19 mm it rejected
tangency and gave the appropriate threshold.

### Canonical replay

Two separate processes ran the CLI build command on all 471 `.firmament` files and
seven `.firmasm` files under `fixtures/Canonical`. A third used the same CLI with an
isolated Firmament build from `b7e451e8`. All three runs agreed on every outcome.
388 inputs built and 90 did not produce a standalone STEP, including scene and
declaration inputs. The latter count includes existing failures and is excluded from
the successful exports. SHA-256 matched on all 388 main outputs and nine extra mold
components. All six Learn lessons also built via the CLI executable in separate empty
working directories and matched their replay hashes.

### One edge on drilled stock

The single-edge route uses the localized fillet or chamfer builder once, then applies the
Compose planar cutter to the retained stock. It no longer materializes each hole separately
or supplies a fictitious hole-first history. The existing 24 combinations of edge and finish
produced byte-identical STEP to the previous build. Clearance refusals still name the recess.

The signed stock frame maps the opening to the correct side of each principal axis.
The six counterbore tests measure entry, exit, shoulder depth and volume. They also check
that AP242 links the diameter to the shaft face alone. A seventh test rejects a blind end.

### Principal face rims on drilled stock

A top rim with compatible holes still uses `ProfileRimCavityRetention`. For other principal
rims, `DrilledBoxFinish` builds the same analytic shell as a bare rim and passes the retained
planes to `PlanarFaceThroughHole`. This removes the per-hole planning pass and records the
actual order of operations. The holes enter from +Z regardless of the selected rim.

The mixed shaft, counterbore and countersink fixture produced byte-identical STEP to the
previous build for both finishes on all six faces. The tests check which four corners
survive reimport. The chamfer cases also measure the two recesses and follow the AP242
diameter to the reimported 4 mm shaft. Both finishes on all four side faces accepted
0.01 mm of material at the counterbore mouth and refused 0.005 mm. The CLI reimported
the +X fillet as one enclosed manifold with 16 faces. Tangency on the original stock
points to the hole declaration. A collision introduced by the rim points to the finish.

A separate diagnostic gap remains outside this through-hole check. In the mixed fixture,
changing Pilot to `Blind(2mm)` builds without a rim. Adding the 1 mm top chamfer gives
`BlindDrillToolCorridorAxialNoFloor` at line 1. This comes from the top Compose path.
The message does not establish that the drill would break through the 10 mm stock.

### Cap holes and cross-drilling

The graph presets and three record-binding cases from the original failure list now pass.
The bound model supplies the final dimensions and inspection requirements. Tests read the
diameter, both tolerance limits and face associations back from AP242 for forwarding and overrides.

`BoxHoleRouteTests` checks the actual builder as well as the geometry. The bottom cap keeps
the authored X and Y. A drilled blind hole must stop with the point inside the material.
A flat floor has no through exit. The two cross-drilled BrepBench fixtures now report
`boundary-compose-cross-drill`. Their STEP files were byte-identical to the previous build.

A separate comparison selected 185 tracked Firmament files containing Box and typed Hole
declarations, excluding files with InlineStep, Include or Import. The same 137 compiled and the
same 48 failed standalone compilation before and after disabling both entries. This is a
comparison of build outcomes only.

The extended affected lane had one failure. The CTC-04 AP242 edition 1 reference drawing
failed the layout audit for H1–H6, with six text/model and eleven text/text overlaps. An
isolated rebuild of Firmament from `3a06bb03` reproduced the same diagnostics. CTC-05 passed
on both builds. A separate drawing change now retries crowded basic-location sheets with
leaders anchored at the projected axis centres. CTC-04 retains all six axis IDs and both
reference parts pass the layout audit.

## Original deletion trial

A tracer over all 1838 corpus fixtures found no document reaching the SemanticHole or CombinedHoleEdgeFinish routes.
They were deleted on that evidence, and the full lane then failed 45 tests in Firmament.Tests. Those tests build
inline sources that are not in the corpus. The original failures were grouped as follows.

| Shape | Tests |
| --- | --- |
| Through holes entered from −Z or ±Y, with one Box edge finish | `BoxSingleEdgeFinishTests` (27), `SingleEdgeFinishTrialTests.ConceptBoundedBox_TakesAFilletRadius` |
| Top-entry through holes with a principal rim fillet | `CombinedFilletHoleTests` (7), `CombinedCountersinkTests.UnsupportedInteractionsRejectAtTheFeature` (2) |
| A hole breaking out through a side face, and its tangency and countersink refusals | `EdgeHoleBreakoutTests` (4) |
| A −Z through hole from a schema graph preset | `FirmamentSemanticSchemaTests.GraphAuthoringPresetsComeFromSchemaAndBuildOnTheirDocumentedHost` |
| Template and record-bound holes outside the lowering's binding | `FirmamentCompileTimeValueBindingTests` (2), `FirmamentScopedDataBindingTests` (1) |

That trial restored the routes and materializers. It established the starting point for the
focused check above.

The corpus trace was not enough evidence. A deletion has to be checked against the full lane, not only against
fixtures.

## Left for cut 1

`ThroughHoleConstructionRecipe`, `ThroughHoleRecipeRequestBuilder`, ProfileStackExtrude,
`SafeCompositionGraphValidator` and `HoleRecoveryExecutor` are reached only from `NativeGeometryRematerializer`. That
is the V1 CIR-only export path (`FirmamentStepExporter`), and it is removed with item 1.3.

## Original lane result

`affected` is green with the routes restored. The trial deletion ran `full`, which produced the 45 failures above. All
other suites passed in that run.
