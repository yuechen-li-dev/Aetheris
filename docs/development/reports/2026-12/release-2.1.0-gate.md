# 2.1.0 release gate: retiring the boolean

2.1.0 is the release that removes `Aetheris.Kernel.Core/Brep/Boolean` (23 files, about 8,400 lines). Both cuts
change what users get, so both ship in 2.1.0 and nothing below goes into a 2.0.x patch. It stays 2.1.0 rather than
3.0.0: V1 was deprecated when V2 shipped, and its removal was always planned. The release notes open with the
breaking changes.

Defaults for cut 1 (see below): drop V1 boolean `ops`, and give `aetheris migrate` a one-shot rewrite of the subset
that maps onto Compose; migrate the LegacyV1 fixtures that translate and delete the rest; delete the Server boolean
endpoints outright (nothing calls them).

Status key: **done** (on master), **open** (work to do), **decide** (needs a product call).

## Cut 2: box-hole bodies on Compose

The intent-level box-hole builder (`BrepBooleanBoxCylinderHoleBuilder.BuildComposition`, the `SafeBooleanComposition`
IR) goes, once nothing builds through it.

| # | Item | Status |
| --- | --- | --- |
| 2.1 | Size-based `Box` + top holes built as `Compose { Base }`: on for 114 of 136 corpus documents (as written, after canonical expansion, or rebuilt from the bound document for Concept `Bounds:` and Concept patterns), with Box face/edge names, hole identity, receipts and the 0.01 mm opening rule, and a top-rim chamfer or fillet. Left: Templates and Concept structs that expose values (Concept resolution reads the Box from text; needs lowering at the route), `AllEdges` roundings, and a few one-offs (`compose-continuous-walls.md`) | open |
| 2.2 | One seamed face per Compose hole wall; volume checks budget segments per quarter turn | done |
| 2.3 | Walls continuous across slabs are one face, planar and curved (`compose-continuous-walls.md`) | done |
| 2.4 | Flat-floored blind holes on the top (`termination: Flat`) | done |
| 2.5 | `Require` / projected `HoleDiameter` PMI on Compose holes | done |
| 2.6 | Exact `Assert Bounds` on bodies bounded by planes, cylinders and cones | done |
| 2.7 | Readers generalized: prism volume over multi-level walls, rectangular-plate query over multi-face hole walls | done |
| 2.8 | Edge finishes on holed Compose plates: top-rim chamfer and fillet with holes, one face per hole wall and countersink cone through the finish | done |
| 2.9 | `Pattern { Source: <Concept points> }` inside Compose | open |
| 2.10 | Hole `From:` a Construction Plane with `End: ThroughAll` on Compose (blind only today) | open |
| 2.11 | `Box` with `bounds:` (Concept-valued stock), and other Box fields, lowered too | open |
| 2.12 | Perforation body and the StandardLibrary cube-with-hole off `BuildComposition` | open |
| 2.13 | Side-face holes (`on: ±X/±Y`) on the old route checked against Compose's side holes | open |
| 2.14 | `BrepBoundedFillet/Chamfer`, `BrepBody.SafeBooleanComposition`: remove the dependency, then the property | open |
| 2.15 | Move `AxisAlignedBoxExtents` and the analytic surface records out of the Boolean namespace (used by LatticeFill, Draft, DFM, EnclosedVoidFacts, STEP normalization) | open |
| 2.16 | Delete: SemanticHole and AirHoleSimpleShaft routes, `ThroughHoleConstructionRecipe`, `ThroughHoleRecipeRequestBuilder`, ProfileStackExtrude's hole path, `SafeCompositionGraphValidator`, `HoleRecoveryExecutor`'s boolean calls | open |
| 2.17 | Re-baseline STEP and topology fixtures once, after 2.8–2.13 | open |

How to know 2.8–2.13 are finished: the 1,741-file corpus run with a tracer on `BuildComposition` reaches it from
no V2 document. See `compose-continuous-walls.md` for what is done.

## Cut 1: the general boolean

`BrepBoolean.Execute` (union, subtract, intersect), the orthogonal-union builder, the pocket, keyway and slot
families, body recognition, `SafeComposition.TryRecognize` and `HoleFeatureRecognition`. No V2 document reaches
them.

| # | Item | Status |
| --- | --- | --- |
| 1.1 | V1 compatibility sources with `ops: add/subtract/intersect`: refuse with one diagnostic pointing at `aetheris migrate`; `migrate` rewrites axis-aligned box/cylinder add/subtract to Compose and refuses the rest by name; migrate or delete the ~78 LegacyV1 fixtures | open |
| 1.2 | `Aetheris.Server` `/union`, `/subtract`, `/intersect` (`KernelEndpoints.cs`): delete | open |
| 1.3 | `FirmamentPrimitiveExecutor` and `CirBrepMaterializer` boolean calls (the V1 primitive bridge) | open |
| 1.4 | V1 auto-hole PMI in `FirmamentStepExporter` (uses `HoleFeatureRecognition`) | open |
| 1.5 | FrictionLab CIR labs that call the boolean: delete or move to a lab-only copy | open |
| 1.6 | Delete the namespace; delete or port its tests | open |

## Release

| # | Item | Status |
| --- | --- | --- |
| R.1 | Release notes: breaking changes (topology of holed boxes and of every Compose body with continuous walls or holes, V1 ops, Server endpoints) | open |
| R.2 | Persistent face identities: check Helios keyed selections and saved projects survive the hole-wall change | open |
| R.3 | Helios: bump the Aetheris pin, resync `src/learn/content.json` (lesson 5 says `vertices: 10`), rerun kernel tests | done (re-pin at release) |
| R.4 | Version props, SDK package version, release lane tag (2.1.0) | open |
| R.5 | Full lane, canonical corpus STEP determinism, Learn lessons build from a clean directory | open |
