# Legacy V1 fixture corpus

This subtree preserves executable TOON-style Firmament regression material that is still exercised by tests. It is intentionally separate from canonical Preview 3 authoring while remaining inside the one `fixtures/` kingdom.

`Corpus/valid`, `Corpus/invalid`, and `Corpus/deferred` classify the former flat corpus by its manifest outcome and explicit unsupported status. The manifests are retained under `Corpus/manifests/`. Other folders preserve examples, experiments, reconstruction inputs, and verification sources without changing their language semantics.

The V1 add, subtract and intersect examples have been retired. The CLI accepts
a limited subset of old inputs through `aetheris migrate`. For editable models
see the [stock regressions](../../Regression/Compose/Stock/) and
[FrictionLab cases](../../../Aetheris.Firmament.FrictionLab/Cases/).
