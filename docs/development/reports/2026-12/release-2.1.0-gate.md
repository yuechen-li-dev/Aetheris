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
| 2.1 | Size-based `Box` + top holes built as `Compose { Base }`: every box-hole document but one planar perforation (2.12), measured by a tracer on `BuildComposition` over the 136. Templates, Expose structs, the compatibility spelling, model-level Patterns, AllEdges rounding, ribs and inline-STEP replacement hosts included (`compose-continuous-walls.md`) | done |
| 2.2 | One seamed face per Compose hole wall; volume checks budget segments per quarter turn | done |
| 2.3 | Walls continuous across slabs are one face, planar and curved (`compose-continuous-walls.md`) | done |
| 2.4 | Flat-floored blind holes on the top (`termination: Flat`) | done |
| 2.5 | `Require` / projected `HoleDiameter` PMI on Compose holes | done |
| 2.6 | Exact `Assert Bounds` on bodies bounded by planes, cylinders and cones | done |
| 2.7 | Readers generalized: prism volume over multi-level walls, rectangular-plate query over multi-face hole walls | done |
| 2.8 | Edge finishes on holed Compose plates: top-rim chamfer and fillet with holes, one face per hole wall and countersink cone through the finish | done |
| 2.9 | `Pattern { Source: <Concept points>; <one Hole with center Item> }` in a Modify on a Compose: one hole per point (`Pattern__i`), at the point's X and Y; a Pattern with more than one element is refused (`concept-point-pattern.firmament`) | done |
| 2.10 | `Hole<Shaft> { From: <Construction Plane>; End: ThroughAll }` on a Compose: a planar-face through hole entering the one face the plane lies on; a Box with such a hole lowers to it (`construction-plane-through-hole.firmament`, both) | done |
| 2.11 | `Box` with `bounds:` (Concept-valued stock), and other Box fields, lowered too: the Box record holds only its resolved size and exposures, and the bound-document lowering builds it as a Compose (the DFM-policy Templates are `bounds:` Boxes) | done |
| 2.12 | Planar perforation on a Box built as a holed Compose (one seamed wall per opening); the `cube_with_cylindrical_hole` library part moved from StandardLibrary to Firmament and built from Firmament source as a Compose (`compose-continuous-walls.md`) | done |
| 2.13 | Side-face holes: the only box side hole on the old route (`region … cut Cylinder` from +X through -X) is an Extrude with a side `Hole<Shaft>`, same centre, radius and centred frame; a blind countersink on top (`end: depth d`) is a flat-floored Compose countersink. A trace of `BuildComposition` over all 1838 fixtures now fires for none | done |
| 2.14 | `BrepBoundedFillet/Chamfer`, `BrepBody.SafeBooleanComposition`: their only production caller is the V1 `FirmamentPrimitiveExecutor` (`ops:`), so they leave with item 1.3 rather than being reworked first | moved to cut 1 (1.3) |
| 2.15 | `AxisAlignedBoxExtents` and the analytic surface records (`AnalyticSurface`, `AnalyticSurfaceKind`, `RecognizedCylinder/Cone/Sphere/Torus`) live in `Brep/Analytic` (namespace `Aetheris.Kernel.Core.Brep`). LatticeFill, Draft, the bounded chamfer, DFM enforcement and the build route no longer import the Boolean namespace; void facts and STEP normalization still read `SafeBooleanComposition` (goes with 1.3) | done |
| 2.16 | Retire the V2 box-hole dispatchers and their private planners. Side breakouts use the prismatic section stack. The [removal report](hole-route-removal.md) covers the 206 focused cases, topology, refusals and STEP replay. V1-only dependencies remain with 1.3. | done ([#849](https://github.com/yuechen-li-dev/Aetheris/pull/849)) |
| 2.17 | Re-baseline STEP and topology fixtures once, after 2.8–2.13 | open |

How to know 2.8–2.13 are finished: the 1,741-file corpus run with a tracer on `BuildComposition` reaches it from
no V2 document. See `compose-continuous-walls.md` for what is done.

## Cut 1: the general boolean

See the [local checkpoint](v1-boolean-retirement.md) for the migration boundary, hole recovery checks and remaining type dependencies.

`BrepBoolean.Execute` (union, subtract, intersect), the orthogonal-union builder, the pocket, keyway and slot
families, body recognition, `SafeComposition.TryRecognize` and `HoleFeatureRecognition`. No V2 document reaches
them.

| # | Item | Status |
| --- | --- | --- |
| 1.1 | V1 compatibility sources with `ops: add/subtract/intersect`: refuse with one diagnostic pointing at `aetheris migrate`; `migrate` rewrites axis-aligned box/cylinder add/subtract to Compose and refuses the rest by name; migrate or delete the legacy fixtures | partial locally, fixture retirement pending |
| 1.2 | Delete the Server operations/boolean endpoint under both document prefixes and the client wrapper | local checkpoint |
| 1.3 | `FirmamentPrimitiveExecutor` and `CirBrepMaterializer` boolean calls (the V1 primitive bridge) | local checkpoint, including hole recovery |
| 1.4 | V1 auto-hole PMI in `FirmamentStepExporter` (uses `HoleFeatureRecognition`) | local checkpoint |
| 1.5 | Remove boolean calls from the FrictionLab CIR experiments | local checkpoint, section and recognition checks run by default |
| 1.6 | Delete the namespace; delete or port its tests | open |

## Release

| # | Item | Status |
| --- | --- | --- |
| R.1 | Release notes: breaking changes (topology of holed boxes and of every Compose body with continuous walls or holes, V1 ops, Server endpoints) | open |
| R.2 | Persistent face identities: check Helios keyed selections and saved projects survive the hole-wall change | open |
| R.3 | Helios: bump the Aetheris pin, resync `src/learn/content.json` (lesson 5 says `vertices: 10`), rerun kernel tests | done (re-pin at release) |
| R.4 | Version props, SDK package version, release lane tag (2.1.0) | open |
| R.5 | Full lane, [canonical STEP replay and clean Learn builds](hole-route-removal.md#canonical-replay). Repeat on the final release revision. | verified locally, repeat at release |
