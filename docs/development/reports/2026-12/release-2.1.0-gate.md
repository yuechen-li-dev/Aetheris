# 2.1.0 release gate: retiring the boolean

Aetheris 2.1.0 retires the general boolean kernel and moves box holes to Compose.
Both cuts change public behavior. The release notes must lead with the breaking
changes. V1 was deprecated in 2.0.0. Its retired operations stay out of 2.0.x patches.

The [retirement report](v1-boolean-retirement.md#fixture-retirement) covers the
last Cut 1 implementation commit `09f6393a`. All 21 projects passed the Windows
affected lane with slow tests enabled. Release qualification is tracked separately
below.

## Cut 2: box-hole bodies on Compose

The V2 routes have moved to Compose. Cut 1 also removes the old box-hole builder and the composition history it stored on bodies.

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
| 2.14 | Remove the occupied-cell fillet, internal chamfer and `BrepBody.SafeBooleanComposition`. Standalone box and corner chamfers remain. | done |
| 2.15 | Keep box extents and analytic records under `Brep/Analytic`. CNC queries read the face boundary. Void checks use shell roles. STEP normalization preserves those roles. | done |
| 2.16 | Retire the V2 box-hole dispatchers and their private planners. Side breakouts use the prismatic section stack. The [removal report](hole-route-removal.md) covers the 206 focused cases, topology, refusals and STEP replay. | done ([#849](https://github.com/yuechen-li-dev/Aetheris/pull/849)) |
| 2.17 | Review changes in STEP wall and seam counts relative to 2.0.0 | done for the [63-input upgrade set](v1-boolean-retirement.md#upgrade-check-against-200), see below |

The old `BuildComposition` entry point is absent from the kernel. See [the retirement checks](v1-boolean-retirement.md) for comparison against the canonical STEP outputs.

### Topology review

The 57 paired exports include 18 with unchanged face, edge, vertex and shell
counts. All 39 count changes fall into three groups.

| Pairs | Change | Check |
| ---: | --- | --- |
| 28 | Fewer coincident seam vertices | Unique vertex positions rounded to 0.000001 mm are identical. The decline in repeated positions equals the decline in vertex count for every pair. |
| 10 | Continuous walls replace faces split at section boundaries | FreeCAD grouped the faces by supporting plane, cylinder or cone. Area on each support agreed within 0.001 mm². The machined mounting block goes from 90 to 29 faces. |
| 1 | The blind shaft's flat floor becomes a drill point | Explicit `termination: Flat` recovers the previous volume and area. |

The only canonical 2.0.0 `Assert Topology` was Learn lesson 5, outside
those 57 pairs. The new lesson expects 10 vertices, retaining 7 faces,
15 edges and one shell. Five other inputs produced no standalone STEP.
The STEP golden tree has no in-place edits relative to 2.0.0. The
retirement removes 19 legacy files and adds four [stock inputs](../../../../testdata/step242/golden/stock/README.md)
with their provenance. Keep the existing platform-specific NIST baselines.
These checks do not establish persistent face IDs.

## Cut 1: the general boolean

See the [retirement report](v1-boolean-retirement.md) for the migration boundary, hole recovery and removal of the general boolean namespace.

| # | Item | Status |
| --- | --- | --- |
| 1.1 | V1 compatibility sources with `ops: add/subtract/intersect`: refuse with one diagnostic pointing at `aetheris migrate`; `migrate` rewrites axis-aligned box/cylinder add/subtract to Compose and refuses the rest by name; migrate or delete the legacy fixtures | done, including fixture migration |
| 1.2 | Delete the Server operations/boolean endpoint under both document prefixes and the client wrapper | done |
| 1.3 | `FirmamentPrimitiveExecutor` and `CirBrepMaterializer` boolean calls (the V1 primitive bridge) | done, including hole recovery |
| 1.4 | V1 auto-hole PMI in `FirmamentStepExporter` (uses `HoleFeatureRecognition`) | done |
| 1.5 | Remove boolean calls from the FrictionLab CIR experiments | done, section and recognition checks run by default |
| 1.6 | Delete the namespace and port or retire its tests | done |

## Release

| # | Item | Status |
| --- | --- | --- |
| R.1 | Breaking changes, migration, topology, drill clearance and API removals | [2.1.0 release notes](../../../release/2.1.0-notes.md) |
| R.2 | Reopen saved Helios workspaces and check named selections across the change | passed for both row orders on the [local browser path](https://github.com/yuechen-li-dev/HeliosCAD/blob/4cfc2bae14d57de09805759d8bab803424697043/docs/development/reports/2026-12/aetheris-2.1.0-upgrade.md) |
| R.3 | Pin the candidate, refresh the learning catalog and test the kernel | [Helios #17](https://github.com/yuechen-li-dev/HeliosCAD/pull/17) pins `d1980775`. Lesson 5 has 10 vertices. All 362 tests passed including the slow gallery. |
| R.4 | Version props, SDK, client, public package checks and release lane defaults | 2.1.0 prepared. Pushing the tag starts publication. |
| R.5 | Serial full lane, [canonical STEP replay and clean Learn builds](v1-boolean-retirement.md#canonical-replay) | see candidate evidence below |

### Candidate evidence

The product revision is `d198077567509819fa3d378d0b4664d46895d404`.
It includes [the direct STEP measurement fix](https://github.com/yuechen-li-dev/Aetheris/pull/851).
The qualification record is separate so Helios can pin the tested bytes.

- Windows `affected --include-slow --jobs 2` passed 7,425 tests with two
  optional drawing checks skipped. The serial `full --jobs 1` run with
  Poppler 26.11.0 passed all 7,427 tests in 21 projects. These local counts
  include one ignored tessellation diagnostic absent in a clean checkout.
- Chrome reopened both local ZIPs saved by the prior Helios pin `0a8b8f4d`.
  The sources and STEP attachments were unchanged. FreeCAD found the 0.5 mm
  entry round on the left bore in all four exports, including reversed rows.
  The browser identified each wall independently. Cloud storage, native
  desktop packaging and arbitrary numeric face IDs were outside this check.
- The packed CLI reproduced all 388 main STEP hashes and nine extra mold
  components among 478 canonical inputs. The same 90 inputs had no standalone
  STEP. All six Learn files built in separate clean directories with matching
  hashes. Replaying the 63 older inputs reproduced all 57 reviewed outputs
  byte for byte and the same six non-exports.
- A clean source archive produced 25 version-aligned public packages.
  An empty-cache consumer restored the libraries, resolved the 5052-H32
  material and reimported the STEP generated by a Forge Host template.

The tag triggers the publishing workflow. Keep publication separate from
qualification and repeat the checks if the product revision changes.
