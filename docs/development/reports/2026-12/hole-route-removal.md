# Removing the old box-hole routes (gate item 2.16)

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

## The routes cannot go yet

A tracer over all 1838 corpus fixtures found no document reaching the SemanticHole or CombinedHoleEdgeFinish routes.
They were deleted on that evidence, and the full lane then failed 45 tests in Firmament.Tests. Those tests build
inline sources that are not in the corpus. All of them still reach the old routes:

| Shape | Tests |
| --- | --- |
| Through holes entered from −Z or ±Y, with one Box edge finish | `BoxSingleEdgeFinishTests` (27), `SingleEdgeFinishTrialTests.ConceptBoundedBox_TakesAFilletRadius` |
| Mixed-direction through holes with a principal rim fillet | `CombinedFilletHoleTests` (7), `CombinedCountersinkTests.UnsupportedInteractionsRejectAtTheFeature` (2) |
| A hole breaking out through a side face, and its tangency and countersink refusals | `EdgeHoleBreakoutTests` (4) |
| A −Z through hole from a schema graph preset | `FirmamentSemanticSchemaTests.GraphAuthoringPresetsComeFromSchemaAndBuildOnTheirDocumentedHost` |
| Template and record-bound holes outside the lowering's binding | `FirmamentCompileTimeValueBindingTests` (2), `FirmamentScopedDataBindingTests` (1) |

The routes and materializers are restored, and 2.16 stays open. Each shape lowers to Compose first, with its
refusals kept in the author's terms. The tests above are the measure: when they pass with the routes deleted, the
deletion lands.

The corpus trace was not enough evidence. A deletion has to be checked against the full lane, not only against
fixtures.

## Left for cut 1

`ThroughHoleConstructionRecipe`, `ThroughHoleRecipeRequestBuilder`, ProfileStackExtrude,
`SafeCompositionGraphValidator` and `HoleRecoveryExecutor` are reached only from `NativeGeometryRematerializer`. That
is the V1 CIR-only export path (`FirmamentStepExporter`), and it is removed with item 1.3.

## Lane

`affected` is green with the routes restored. The trial deletion ran `full`, which produced the 45 failures above. All
other suites passed in that run.
