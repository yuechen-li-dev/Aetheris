# Exact B-rep layer in OpenUSD

Proposed design, 2026-12-16. Not implemented.

**Goal.** Save a part as ordinary OpenUSD that any USD tool can open, plus an
Aetheris layer that holds the exact B-rep, its semantic identity and the inputs
of its STEP export. Aetheris reopens that file without recompiling Firmament and
can write the same AP242 file the original build wrote.

## What STEP loses, and where

Every curve and surface kind in `BrepBody` has an exact STEP counterpart
(`Line3`, `Circle3`, `Ellipse3`, `Hyperbola3`, `BSpline3`; `Plane`, `Cylinder`,
`Cone`, `Sphere`, `Torus`, `LinearExtrusion`, `SurfaceOfRevolution`,
`BSplineSurfaceWithKnots`, `Ellipsoid`). Equation curves become B-splines with a
`maxDeviation` budget **before** the B-rep exists. So:

| Information | Lost at | Carried by this layer |
| --- | --- | --- |
| Stable semantic identity: selectors, roles, owning feature (`face(Mount.Wall)`, `HoleWallFace`) | B-rep → STEP | Semantic correspondence arrays |
| Kernel topology identity, boundary roles, pcurve choices, shell order | B-rep → STEP (re-derived on import) | Columnar B-rep |
| The exact inputs of the STEP export (semantic PMI, export options) | Not stored anywhere today | Export manifest |
| The equation behind a fitted B-spline | Firmament → B-rep | Embedded Firmament source (provenance) |

The layer is lossless with respect to the kernel's B-rep. It does not make
equation geometry exact inside the B-rep; that would need a new curve kind and
is out of scope.

## File shape

One `.usda` file. Non-Aetheris tools see a normal `Xform` with a `Mesh`.

```usda
#usda 1.0
(
    defaultPrim = "Part"
    metersPerUnit = 0.001
    upAxis = "Z"
    customLayerData = {
        dictionary aetheris = {
            string formatVersion = "1.0"
            string kernelVersion = "2.1.0+3b6e951b"
        }
    }
)

def Xform "Part" (kind = "component")
{
    custom string aetheris:sourceName = "inspection-block"

    def Mesh "Display" { ... }              # existing display mesh writer

    def Scope "AetherisBrep"
    {
        custom string aetheris:brep:contentSha256 = "..."
        custom double3[] aetheris:brep:vertexPoints = [...]
        custom int2[] aetheris:brep:edgeVertices = [...]
        ...
    }

    def Scope "AetherisExport" { ... }      # STEP inputs and expected hash
    def Scope "AetherisSource" { ... }      # optional Firmament provenance
}
```

- **Untyped `Scope` plus `custom` attributes** under the `aetheris:` namespace.
  A typed schema such as `def AetherisBrep` needs a registered plugin, and tools
  without it warn or drop the prim. USD tools keep unknown custom attributes.
- **USDA only in v1.** There is no USD library dependency; writers already emit
  USDA by hand. Binary `.usdc` (crate) is deferred. Reading crate is a format
  project of its own.
- Units are millimetres. Geometry values in `AetherisBrep` are in the kernel's
  frame; the display mesh can carry a transform, the B-rep never does.

## B-rep encoding

Columnar arrays, one entry per entity, ordered by kernel id. A 100k-face part
stays one prim. Variable-length lists use offset-and-flat arrays (CSR):
`faceLoopOffsets` holds n+1 offsets into `faceLoops`.

| Group | Attributes |
| --- | --- |
| Vertices | `vertexIds`, `vertexPoints` |
| Edges | `edgeIds`, `edgeVertices` (int2), `edgeCurve`, `edgeTrim` (double2, NaN = none), `edgeSense` |
| Coedges | `coedgeIds`, `coedgeEdge`, `coedgeLoop`, `coedgeNext`, `coedgePrev`, `coedgeReversed`, `coedgePcurve` (−1 = none) |
| Loops | `loopIds`, `loopCoedgeOffsets` + `loopCoedges`, `loopVertex` (−1 = edge loop), `loopRole` (outer, inner, none) |
| Faces | `faceIds`, `faceSurface`, `faceAligned`, `faceLoopOffsets` + `faceLoops` |
| Shells, bodies | `shellIds`, `shellFaceOffsets` + `shellFaces`; `bodyShellOffsets` + `bodyShells`; `outerShell`, `innerShells` |
| Curves, surfaces | `curveKind` / `surfaceKind` (token), `curveParamOffsets` + `curveParams` (double), same for surfaces |
| Pcurves | `pcurveKind`, `pcurveDomain`, `pcurveParamOffsets` + `pcurveParams` |
| Loop parameters | vertex-loop parameter bindings, as parallel arrays |

Each geometry kind has a fixed parameter layout in a table in the format spec.
For example, `Circle3` is center(3), normal(3), xAxis(3), radius(1). `BSpline3`
is degree, rational flag, counts, knots, multiplicities, control points, then
weights. Writing the layout table is the first implementation step.
`Unsupported` curves are refused at save time.

**Exact doubles.** Write every double with the shortest round-trip form (`R`)
and parse it back with invariant culture. Acceptance requires bitwise equality,
not tolerance.

**Small nested reports.** `FaceOrientationReport`, `PcurveRecoveryReport`,
`ImportQualification` and `SourceStepTextHash` all affect STEP export. Store
each as one canonical JSON string through the existing source-generated JSON
contexts, not as arrays. They are small and change shape more often than
topology does.

## Semantics

`SemanticTopologyCorrespondence` becomes parallel arrays on `AetherisBrep`:
`semStableId`, `semKind`, `semRole`, `semSource`, `semEntityKind` (face, edge,
loop, vertex), `semEntity` (kernel id), `semSelector` (empty = none),
`semAddressability`, `semAlias`, `semParent`, plus `bodyStableId` and the
provenance chain. Source spans are stored only with embedded source, because
they point into it.

## STEP export inputs

`AetherisExport` stores what `Step242Exporter.ExportBody(body, pmi, options)`
received: the semantic PMI list as canonical JSON, the option values that
affect output (preflight policy and mode, distance accuracy, product name, id,
description, header metadata), and `stepSha256` of the STEP that build wrote.
Reopening re-exports from the stored body and compares the hash. A mismatch
is an error naming both hashes, never a silent different file.

## Provenance and cache

`AetherisSource` holds the root Firmament source, its lock file and module
resources, and their hashes. **Save** (a Helios project) embeds it. **Export**
omits it unless `--include-source` is given, because sharing the file would
otherwise share the design source. With source, Aetheris can recompile or edit
the part. Without it, the part opens read-only with full semantics, which is
still more than an imported STEP file.

### A stable format contract

The B-rep layer has its own version, independent of kernel releases. The kernel
changes often. The layer's meaning does not.

- `formatVersion` is `major.minor`. Within a major version, changes are
  additive only: new optional attributes, never a changed meaning or layout.
  Every later kernel reads every file of a major version it supports.
- A new major version is a deliberate break with a written migration. Readers
  keep reading the previous major version for at least one release cycle.
- `kernelVersion` is recorded for diagnosis. It never decides whether a file
  is readable.

Two uses with different trust rules:

- **Cache.** `build part.firmament` loads `part.usda` when `sourceSha256` and
  the dependency hashes match. A kernel update does not invalidate it. The cost
  is explicit: a newer kernel that would build a different body for the same
  source keeps serving the stored one until the source changes. `--strict-kernel`
  also requires `kernelVersion` to match and rebuilds otherwise.
- **Interchange.** A file without source, or with stale source, is used only
  after `TopologyGraphValidator`, `BrepBindingValidator` and the content hash
  pass.

## Reading rules and edits made elsewhere

- `contentSha256` covers the canonical B-rep arrays. A mismatch refuses the
  B-rep with `usd-brep-content-mismatch`.
- A changed display mesh is ignored and regenerated from the B-rep. The B-rep
  is authoritative.
- A file another tool re-saved as USDA with different whitespace or attribute
  order still reads: the parser is order-insensitive and the hash covers
  values, not text.
- Crate files are refused with `usd-binary-unsupported`, which says to export
  USDA.
- An unsupported major version is refused with `usd-brep-version-unsupported`.
  A newer minor version of a supported major is read, and attributes the reader
  does not know are ignored, because a minor version only adds optional ones.

## Commands

- `aetheris build part.firmament --usd part.usda` writes the file next to
  STEP.
- `aetheris build part.usda --output part.step` re-exports STEP from the stored
  body and checks `stepSha256`.
- `aetheris inspect part.usda --ir brep` prints the stored body with the same
  printer as a compiled part. Diffing the two is the round-trip check.
- Helios save and open come after the CLI path is qualified.

## Acceptance

1. For every Canonical fixture that produces a body: Firmament → body → USDA →
   body is equal entity for entity and bit for bit, and STEP from the reloaded
   body is byte-identical to the direct export.
2. Writing the same part twice gives byte-identical USDA.
3. `inspect --ir brep` output of the original and the reloaded body is identical.
4. Tampered content, a changed source, a different kernel version, crate input
   and an unknown version each produce their named diagnostic.
5. Opening from USD is measured against compiling, on the bearing mount and the
   planetary showcase. The cache claim ships with those numbers.
6. Optional CI check: `usd-core` (pxr) opens the file and keeps every
   `aetheris:` attribute through a save.

## Not in v1

Assemblies (natural fit later: one part layer per definition, referenced by
occurrences), binary crate, a registered schema plugin, a curve kind for exact
equation geometry, and proposing the layer to the Alliance for OpenUSD. That
proposal should wait until acceptance 1 holds across the corpus.

## Decisions

1. Source: embedded on save, omitted on export unless `--include-source`.
2. Versioning: a stable `formatVersion` contract; kernel version is
   informational; `--strict-kernel` opts into exact matching.
3. One file.
