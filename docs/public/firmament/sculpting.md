# Bounded mathematical sculpting and patch replacement

Authoring uses the shared AST and compile-time value binder, with camelCase
fields and historical PascalCase aliases. A single Model owns its states,
SurfacePatch and compact SectionChain declarations and selects one `output`.
Unknown statements/fields, duplicate singleton operations and unsupported header
placements reject. `schema Sculpting` is optional. `BodyState { input: body }`
retains an admitted engineering product through its normal compiler. The legacy
`size`/`Hole` constructor describes the rectangular housing, with optional holes.
Its compact Station-based SectionChain
form remains distinct from the framed Profile-based SectionChain frontend.

Sculpting supports bounded mathematical shaping and locality-preserving region modification, plus direct rectangular patch replacement. Trim closure works for the admitted housing: qualified surface intersections derive the outer boundary, face-local pcurves qualify every trim, circular inner loops preserve openings, and an imported `ADVANCED_FACE` can receive a bounded support-surface graft. SURF-X2 adds a qualified two-support crown-to-planar-shoulder `BlendBoundary` that generates and deterministically judges exact non-rational polynomial candidates. This is not full general surfacing.

Sculpting is a lower-authority escape hatch for geometry that an engineering feature such as `Boss`, `Pocket`, `Hole`, `Sweep`, `Fillet`, or `Chamfer` cannot express. Prefer those features whenever they carry the intended engineering meaning.

## Stock under a Bézier patch

`BodyState` can build a solid with a Bézier roof, four vertical walls,
and a planar floor. The walls end on the roof's four UV boundary curves. See
the [Bézier dome model](../../../fixtures/Regression/Sculpting/BrepBench/bezier-dome.firmament).

In `UnderPatch`, `floor` gives the floor's Z coordinate. Supply two to sixteen
`controlRow` entries with the same number of XYZ points in each row, also
between two and sixteen. Rows advance along X and points within a row advance
along Y on an even rectangular grid. All control heights must exceed `floor`.
The [degree-15 dome](../../../fixtures/Regression/Geometry/BrepBench/high-degree-bezier-dome.firmament)
uses sixteen rows of sixteen points.

For a bilinear roof, `RoundFootprint { center: [x, y]; radius: r }` keeps a
vertical cylinder under the patch. Add `boreRadius` for a concentric through
bore. The disk must fit inside the control net and the compiler must prove
positive stock height on it. The bilinear roof and cylindrical walls are
exact. Their shared spline trim has a bounded positional fit. See the [bored
saddle drum](../../../fixtures/Regression/Geometry/BrepBench/saddle-drum-bored.firmament).

`Blend <name> { side: South; radius: <length> }` rounds the roof edge on the
minimum-Y wall. The compiler solves rolling-ball contact, fits the trimmed roof
and blend as non-rational B-splines, and shares their boundary. See the
[rounded dome model](../../../fixtures/Regression/Fillet/BrepBench/bezier-dome-one-edge.firmament).
The blend requires a rectangular footprint and bicubic roof and rejects radii that exceed the stock limits
or fail the sampled fit and monotonicity checks. `UnderPatch` admits one blend
on the south edge.

## Ruled semicircular blend

A `BodyState` can construct a semicircular solid with a ruled top rim. In its
[complete Firmament model](../../../fixtures/Regression/Chamfer/BrepBench/variable-distance-semicircular-rim.firmament),
`Blend` selects `kind: Chamfer` and `section: Semicircle`. The stock extends
from Z = 0 to `height` with the given `radius`. The arc runs counterclockwise
through 180 degrees from `startAngle` about +Z.

`setbacks` gives the two positive endpoint lengths. Both the radial and
vertical setbacks vary linearly by angle, pairing the same angle on the upper
spiral and the side helix. Both values must be smaller than the radius and
height. The compiler fits matching spline rails and gives them to the same
ruled lowerer as SectionChain. This form admits one semicircular rim per
constructed body.

## Ruled box edge blend

A `BodyState` with `Blend` of `kind: Fillet` and `section: BoxEdge` rounds
the vertical edge between the +X and +Y faces of a box starting at the origin.
The [complete Firmament model](../../../fixtures/Regression/Fillet/BrepBench/variable-radius-edge.firmament)
sets `size` to the X, Y, and Z lengths and `radii` to the two quarter-circle
radii at Z = 0 and Z = height. Both radii must be positive and smaller than
the width and depth. The compiler fits compatible spline rails to the two
quarter circles and joins points at equal angles by straight generators.

## Body states

There are now two explicit representations. `BodyState` / `SculptState` retain
exact BRep authority and can export STEP within their admitted capabilities.
`MeshState` builds a subdivision control cage from a qualified box, sphere, or
capped SectionChain. Cage edits include creases, vertex movement and positive
scaling. Box and sphere cages also support explicit finite refinement. It exports STL or GLB with a replay/provenance sidecar;
it cannot export STEP. The source exact body remains unchanged. See the
[complete syntax and examples](../reference/language/domains-and-modules.md#exact-face-edits-and-mesh-sculpting).

Every accepted operation consumes exactly one immutable semantic `BodyState` and produces a new one:

```text
Base -> CrownRaised
Base -> CrownHigh
```

Both variants can share `Base`; neither mutates it or the other. State IDs are deterministic hashes of the predecessor and canonical operation contract. Ordinary authoring always references the current predecessor, not topology from an arbitrary historical state.

`BodyState` is reconstructed from a versioned typed `ConstructionState`. Its authority is a `BaseConstruction` plus an ordered list of semantic operations such as `OffsetRegion`, `ReplaceRegion`, `BlendBoundary`, `HoleFeature`, `AddSectionChain`, and `RemoveSectionChain`. Base recipes cover a `Housing`, an `EngineeringSource` retaining its engineering source, source file and selected body, an authored ruled blend, or stock built with `UnderPatch`. Each retained operation records stable identity, payload version, authored inputs, predecessor/output relationship, reads, `MayModify`, authorized envelope, preservation contracts, `GeometricDelta`, and validation evidence. The BRep, retained STEP and effective housing recipe are realized evidence, not design-history authority.

Rebuild means realizing the base and replaying operations in order. Each operation validates against its newly realized predecessor. If operation N fails, no State N is returned and State N-1 remains authoritative with `bodystate-operation-replay-failed` evidence. Serialization uses the explicit `aetheris.surfacing.construction-state` schema; typed BSpline patch data round-trips along with housing, source and SectionChain recipes. Opaque delegates and generic Boolean history are not admitted. Patch fingerprints include the effective support/control net; SectionChain fingerprints include frames, knots, seam and correspondence, so equal names and control counts do not imply equal states.

### Construction and operation boundaries

The [engineering-body example](../reference/language/domains-and-modules.md#bodystate-keep-an-engineering-body)
preserves the original STEP, including authored PMI. It assigns no synthetic
housing crown, hole pattern or mounting interface to an arbitrary body.
The retained engineering STEP keeps its authored Model/product name. The export
API rejects a conflicting product-name override; rename the source Model and
rebuild when a different product identity is intended.
Replay runs the same engineering compiler and resolves resources relative to
the retained source file. Replaying after an external dependency changes can
produce a different state identity; the source recipe is not a frozen copy of
every referenced file.

The `size` constructor admits a hole-free housing. Such a state has no
`MountingHolePattern` entity or hole PMI. The established housing adapter retains
its historical datum/tolerance annotations for compatibility. Mixed hole
diameters now emit separate diameter quantities and face sets, rather than
incorrectly assigning the first diameter to every hole. Prefer explicit PMI in
ordinary engineering source for production annotation policy.

| Operation | Current admitted construction |
| --- | --- |
| OffsetRegion | Rectangular HousingCrown; not a replacement patch or arbitrary named face. Offset remains the housing recipe's crown height above its base plane. |
| ReplaceRegion / BlendBoundary | Qualified housing crown/patch replacement and documented planar-shoulder supports. |
| HoleFeature | Housing top/footprint frame; retains an existing east-attached SectionChain across repeated holes. |
| AddSectionChain / RemoveSectionChain | One qualified housing attachment or through-duct construction. |

These housing materializers do not graft arbitrary operations onto arbitrary BReps.
They reject engineering-source bodies with
`bodystate-operation-capability-unsupported`. A reconstruction that cannot
retain an earlier SectionChain rejects with
`bodystate-history-capability-unsupported`; the predecessor remains authoritative.
No operation may silently remove an earlier attachment or duct.

The engineering-source `ReplaceRegion` adapter has a bounded exact graft owner.
It admits a full-domain non-rational bicubic Bezier graph over one native planar
four-line face, with outward displacement on its unchanged affine parameter
grid. `inspect --json` reports current `FaceN` handles, `EdgeN` boundaries and
endpoint positions. Bind all four patch boundaries explicitly, authorize the
target with `mayModify`, and name unaffected face associations in `preserve`.
The [complete example](../../../fixtures/Regression/GenericSculpting/exact-face.firmament)
retains all edge curves, vertices, topology, neighboring supports and source face
provenance. Its replaced face alias becomes stale; the named patch is the
current successor. Replay uses the existing typed `ReplaceRegion` operation.

This source-level adapter rejects imported engineering sources, raw STEP PMI
without an editable projection, and edits to faces carrying qualified PMI or
assembly interfaces. The predecessor keeps its complete source/PMI. It does not
pretend to preserve associations by proximity or by changing a dimension's
meaning. The older bounded imported-face API retains its separate compatibility
contract. G1/G2 face grafts, holes in the edited face, arbitrary control-net
deformation and global `NoSelfIntersection` proof are outside this adapter;
those requests reject explicitly. Exact graph edits check control-hull locality,
boundary correspondence, pcurves, orientation and BRep export preflight.

Mesh sculpting likewise reports `selfIntersectionStatus: NotCertified`.
Enclosure, directed winding, connected vertex fans and local foldover checks
are useful checks, not a global collision certificate. Protected cage vertices
are exact successor contracts. Finite evaluated quads become triangles at
export; GLB uses flat per-triangle normals for the legacy finite projection and crease-aware smooth normals for the limit preview.
No source is silently reconstructed as a housing or converted to a mesh.

The direct C# imported-face adapter retains imported topology/provenance and
supports its bounded support-surface graft. It does not carry a replayable
source recipe and exposes no `ConstructionAuthority`; whole-housing edits on
that state reject before discarding imported provenance. Its retained-body and
graft identities include actual geometry. This is distinct from a BodyState
created from an admitted engineering-source import, whose source recipe can be
replayed by the engineering compiler.

## Fit a subdivision cage to a SectionChain

The [compact mouse study](../../../fixtures/Canonical/Sculpting/compact-mouse.firmament)
builds an exact exterior from six cross-sections, fits a cage to it, then branches
into two edits. Its final transition meets a small planar crown cap with
[`endContinuity: G2`](section-chains.md). Both edits reuse the same parting rim.
Use `inspect --json` to see the cap join evidence, cage handles and sampled fit.

```powershell
aetheris inspect fixtures/Canonical/Sculpting/compact-mouse.firmament --json
aetheris build fixtures/Canonical/Sculpting/compact-mouse.firmament --state Exact --out artifacts/local/compact-mouse/exact.step
aetheris build fixtures/Canonical/Sculpting/compact-mouse.firmament --state PalmComfort --out artifacts/local/compact-mouse/palm.glb
aetheris build fixtures/Canonical/Sculpting/compact-mouse.firmament --state LowFront --out artifacts/local/compact-mouse/low-front.glb
```

- `cage: SectionChain` uses a `BodyState` that references a native, capped G1
  SectionChain. Each section has four corresponding spans and each transition
  face must have a single non-rational polynomial patch. Section and span names
  identify the cage vertices on authored stations. Use `regions` in `Move` or
  `Scale` to select a whole station (including its cap) or a transition such
  as `Palm_To_Crown`. Use `vertices` for individual handles.
- `segments` sets the sample intervals per profile span and per transition.
  Increase it within the shared face budget when the initial fit is too coarse.
  `maximumDeviation` bounds the sampled initial fit to the exact transition
  faces and limits export quantization. Successor edits can depart from the
  blockout while satisfying their rim budget.
- `rimSection` names the first or an internal station. The first station is the
  default. The rim is a sharp loop and `maximumRimDeviation` bounds its sampled
  Catmull–Clark limit curve against the exact section before and after every
  edit. The start cap also has a sharp boundary.
- `previewLevels` controls limit-surface sampling for export without increasing
  the authored cage density. It accepts 1 through 4 for SectionChain and
  defaults to 2, subject to the evaluated face budget. Box and sphere cages
  default to 0 and accept 1 through 4 to sample their limit surfaces. Limit
  previews use smooth GLB normals within each fan and split shading at sharp edges.

The fit reports position deviations at cage vertices and transition cell
centres. Rim deviations use eight samples per cage edge. These are sampled
measurements. SectionChain cages reject explicit topology subdivision and
isolated sharp-edge ends in limit evaluation. Export the source B-rep as STEP
and the edited SubD as GLB or STL. See the [MeshState reference](../reference/language/domains-and-modules.md#exact-face-edits-and-mesh-sculpting).

## Displace the surface with a named brush

The [compact mouse source](../../../fixtures/Canonical/Sculpting/compact-mouse.firmament)
uses a functional `Feature` to lower the nose over a localized area. Publish
the anchor inside the seed cage. Each anchor resolves to the limit sample at
the start of its named span on the named section.

```firmament
// Inside the cage conversion MeshState Seed
SurfaceAnchor Nose { section: Shoulder; span: FrontRight }

// Inside the Model
Feature LowerNose(anchor: SurfaceAnchor, drop: Length) -> Brush {
    return Brush {
        center: anchor
        radius: 18mm
        offset: [0mm, 0mm, -drop]
        falloff: Smooth
    }
}
MeshState LowFront {
    input: Seed
    preserve: [Rim]
    Feature NoseDip = LowerNose(anchor: Seed.Nose, drop: 0.6mm)
}
```

The brush follows cage edges measured between limit samples. This gives an
approximate surface distance in millimetres that stays independent of the
export preview density. `offset` is the world-space control displacement at
the center, falling smoothly to zero at the radius. The cage's qualified
rim always blocks propagation. Named regions in `preserve` also pin their
controls and block propagation. An anchor on a pinned region rejects.

Run `inspect --json` to list `surfaceAnchors`. Build with `--state LowFront
--out artifacts/local/compact-mouse/low-front.glb --json` to get the
`brushEffect` report. It compares corresponding limit positions before and
after the edit at the exported sampling density and reports displacement at
the anchor, maximum sampled displacement, and maximum sampled rim movement.
`sectionFit.rim` gives the separate absolute deviation from the exact B-rep.
Surface anchors and smooth displacement brushes currently require a SectionChain cage.

## Export a surface mount

Use a named `SurfaceMount` in a SectionChain cage conversion to publish a
position and orientation for a part that follows the sculpted surface. The
[sports coupe model](../../../fixtures/Canonical/Sculpting/sports-coupe/body.firmament)
uses mounts for the lights and side mirrors.

```firmament
// Inside the conversion MeshState Seed
SurfaceMount HeadlampLeft { section: FrontFlare; span: Top; at: 0.855 }
```

- `section` selects an interior section and `span` names a smooth span of
  that section. `at` is a dimensionless span parameter strictly between
  0 and 1. Terminals and creased spans reject.
- The position interpolates between the exported limit samples. Directions
  are estimated from that span and its neighboring cage rows. The frame
  is right-handed with X along the section chain, Y across the surface,
  and Z outward. Coordinates are in the model's authored frame.
- `inspect --json`, build JSON, and the `.sculpt.json` sidecar expose
  `surfaceMounts` for the selected state. The mount is re-evaluated
  on each successor and during sidecar replay. An edit that removes its
  local support or leaves a degenerate frame rejects.

## Recess and fair a wheel opening

The [compact mouse](../../../fixtures/Canonical/Sculpting/compact-mouse.firmament)
uses a named `Recess` to form a wheel pocket and a named `Fair` to relax
the lip. The [wheel source](../../../fixtures/Canonical/Sculpting/compact-mouse-wheel.firmament)
builds a separate exact cylindrical STEP solid in the same coordinates.

```firmament
MeshState WheelOpening {
    input: LowFront
    preserve: [Rim]
    Recess WheelLip {
        center: [-28mm, 0mm]
        size: [24mm, 15mm]
        floor: 14mm
        lip: 1.4mm
    }
}
MeshState WheelFaired {
    input: WheelOpening
    preserve: [Rim]
    Fair SoftenLip {
        regions: [WheelLip]
        maximumMovement: 0.3mm
        iterations: 3
    }
}
```

To parameterize the movement budget, declare the following functional Feature
in the model and use `Feature SoftenLip = RelaxWheelLip(limit: 0.3mm)`
inside `WheelFaired` in place of the inline `Fair`.

```firmament
Feature RelaxWheelLip(limit: Length) -> Fair {
    return Fair {
        regions: [WheelLip]
        maximumMovement: limit
        iterations: 3
    }
}
```

From the repository root:

```powershell
New-Item -ItemType Directory -Force artifacts/local/compact-mouse
aetheris build fixtures/Canonical/Sculpting/compact-mouse-wheel.firmament --out artifacts/local/compact-mouse/wheel.step
aetheris build fixtures/Canonical/Sculpting/compact-mouse.firmament --state WheelFaired --out artifacts/local/compact-mouse/shell.glb
aetheris compare fixtures/Canonical/Sculpting/compact-mouse.firmament --before WheelOpening --after WheelFaired --section-y 0 --wheel artifacts/local/compact-mouse/wheel.step --minimum-clearance 1 --out artifacts/local/compact-mouse/compare.svg --json
```

- `Recess` uses the XY `center` and `size` to select upward-facing cage
  faces. The footprint is a selection window. The resulting lip follows the
  selected patch boundary. The patch must form a single disk above the
  protected rim. `floor` specifies the pocket floor's absolute Z and
  `lip` gives the upper lip drop below its boundary controls. The blind
  pocket includes walls and a floor. The operation publishes its name as
  a cage region.
- `Fair` relaxes the controls of the specified `regions` over 1–16
  `iterations`, defaulting to 3. The qualified rim, crease controls, and
  regions named in `preserve` stay pinned. `maximumMovement` caps
  displacement from the input. Build JSON reports sampled limit displacement
  and the change in RMS normal turning between neighboring quads formed from
  the cage's limit positions.
- `compare` pairs samples from two states with a common exact source, the
  same cage topology, and the same preview level. It reports peak, RMS,
  and sampled rim movement. Use `--out` for matched oblique views and a
  Y-plane section. Use a comparison pair after the recess when
  evaluating fairing, since creating the recess changes topology.
- `--wheel` accepts a placed STEP solid bounded by a full circular
  cylinder along Y and two planar caps. With `--minimum-clearance`, the
  after state must meet the supplied distance in millimetres. The report bounds
  separation between the exact cylindrical wheel and each exported mesh's
  triangles. The clearance applies at that tessellation and the authored
  wheel placement.

## Sculpt both grips with a mirrored stroke

The [compact mouse](../../../fixtures/Canonical/Sculpting/compact-mouse.firmament)
defines one stroke along the right shoulder and palm. Its reflected stroke
uses the model's `Stations.Centerline` Concept plane at Y = 0. The example
adds `SideGrips` after the faired wheel opening.

```firmament
MeshState SideGrips {
    input: WheelFaired
    preserve: [Rim]
    Stroke RightGrip {
        path: [WheelFaired.GripFront, WheelFaired.GripRear]
        radius: 13.5mm
        offset: [0mm, 1.8mm, -0.5mm]
    }
    Mirrored Stroke LeftGrip from RightGrip { across: Stations.Centerline }
}
```

```powershell
New-Item -ItemType Directory -Force artifacts/local/compact-mouse
aetheris build fixtures/Canonical/Sculpting/compact-mouse.firmament --state SideGrips --out artifacts/local/compact-mouse/grips.glb --json
aetheris compare fixtures/Canonical/Sculpting/compact-mouse.firmament --before WheelFaired --after SideGrips --out artifacts/local/compact-mouse/grip-motion.svg --json
```

- `path` takes 2–32 unique named surface anchors on the immediate
  predecessor. Each consecutive pair is connected by a shortest path along
  cage edges, measured between limit positions. This follows the surface
  at cage resolution. The qualified rim and regions in `preserve` block
  both path routing and the spread of the stroke.
- `radius` is the edge-following distance out from the path. The smooth
  falloff reaches zero at that radius. `offset` is the world-space control
  displacement at full influence. The optional `falloff: Smooth` is the
  default.
- The [Mirror form](../reference/language/reuse.md#mirror-and-radial-symmetry)
  pairs one named `Stroke` with one optional `Mirrored Stroke` in the same
  state. `across` takes a named plane. Reflection maps the routed controls
  and reflects the offset vector. Both footprints are evaluated on the same
  input. Their overlap blends the vectors while capping the total strength
  at one pass.
- The mirrored form requires a SectionChain cage with unique reflected
  partners within 0.000001 mm, matching reflected quad connectivity and
  creases, and symmetric protected controls. It rejects a cage that fails
  correspondence. A standalone `Stroke` works without a mirror plane.
  The source stroke can also come from a functional `Feature` that
  returns `Stroke`.
- Build and compare JSON report path size, moved controls, peak and RMS
  sampled movement, and rim movement. For a mirror, the report also gives
  the reflected offset, the overlap count, and the worst reflected error
  over matched limit samples. The export sidecar retains the stroke and
  mirror derivation for replay.

## Shape a wheel arch with a spline

The [sports coupe front clip](../../../fixtures/Canonical/Sculpting/sports-coupe-front-clip.firmament)
uses one side-view `FrontArch` profile to cut the two front wheel wells.
The [tire envelope](../../../fixtures/Canonical/Sculpting/sports-coupe-front-tire.firmament)
is an exact cylinder in the same model coordinates.

```firmament
MeshState Arches {
    input: Seed
    preserve: [Nose]
    Cutout RightFrontArch {
        profile: FrontArch
        side: Right
        outer: 895mm
        returnDepth: 500mm
        blendTo: 1010mm
    }
    Mirrored Cutout LeftFrontArch from RightFrontArch { across: Layout.Centerline }
}
```

```powershell
New-Item -ItemType Directory -Force artifacts/local/front-clip
aetheris build fixtures/Canonical/Sculpting/sports-coupe-front-tire.firmament --out artifacts/local/front-clip/tire.step
aetheris build fixtures/Canonical/Sculpting/sports-coupe-front-clip.firmament --state Arches --out artifacts/local/front-clip/clip.glb
aetheris compare fixtures/Canonical/Sculpting/sports-coupe-front-clip.firmament --before Seed --after Arches --wheel artifacts/local/front-clip/tire.step --steering-lock 32 --suspension-bump 65 --minimum-clearance 20 --out artifacts/local/front-clip/compare.svg --json
```

- The profile is an XZ outer loop with one horizontal sill and up to eight
  contiguous, X-monotone cubic spans. Model +Z is up. `Right` uses -Y and
  `Left` uses +Y. The mirrored form derives a second operation from the same
  profile across a named center plane at Y = 0.
- `outer` is a lateral reference distance from Y = 0. The return begins at
  `outer - returnDepth` and blends to full relief over one quarter of the
  return depth. `blendTo` sets the height above which the cage stays fixed.
  All profile controls must stay below it. The qualified rim and explicitly
  preserved controls cannot be moved by the cutout.
- The cutout lifts existing lower side and underbody cage rows to form an
  underside-open wheel well. Cage resolution controls how closely the
  sampled lip follows the guide. Each cutout publishes a named region on its
  lip. The fixture's `TunedLips` state uses both names in `Fair`.
- `--steering-lock` moves the exact tire envelope about its Z-aligned center
  pivot through the range from negative to positive lock.
  `--suspension-bump` translates the tire upward from nominal through the
  given travel. The command combines conservative clearance bounds at grid
  poses with a bound on between-pose motion. The result applies to the
  exported shell triangles and that idealized wheel motion.

## Build the Claude-mobile

The [sports coupe example](../../../fixtures/Canonical/Sculpting/sports-coupe/body.firmament)
extends the wheel-arch workflow to a complete fastback with a character livery. One G1
SectionChain defines the body from nose to tail. A second defines the
[cabin and roofline](../../../fixtures/Canonical/Sculpting/sports-coupe/cabin.firmament).
The front and rear cubic arch profiles each drive a mirrored pair.
`Skin` fairs all four named arch lips in one state.

From the repository root, build the three SubD parts and the two revolved
wheel parts, then package the GLBs with Python, NumPy, and Pillow.

```powershell
$source = 'fixtures/Canonical/Sculpting/sports-coupe'
$out = 'artifacts/local/sports-coupe'
New-Item -ItemType Directory -Force $out
foreach ($part in 'body', 'cabin', 'trim') {
    aetheris build "$source/$part.firmament" --out "$out/$part.glb"
}
foreach ($part in 'tire', 'rim') {
    aetheris build "$source/$part.firmament" --out "$out/$part.step"
    aetheris mesh "$out/$part.step" --format glb --output "$out/$part.glb"
}
python -B "$source/package.py" $out
```

The package assigns materials, attaches lamps and mirrors to the published
[surface mounts](#export-a-surface-mount), and instances the wheels.
`claude-mobile.glb` includes the painted eyes, lashes, smile, and livery as
embedded PNG textures. The GLB uses metres, +Y up and -Z forward. It has four named
wheel pivots with a local +X axle. The cabin uses opaque glazing over the
closed body. The asset is a single-resolution exterior intended for
visual evaluation. Keep the native mesh sidecars to replay the Firmament
body and cabin independently.

## Bounded region sculpting

The current operation is `OffsetRegion`. The canonical controller-cover example is [`fixtures/Canonical/Sculpting/sculpted-housing.firmament`](../../../fixtures/Canonical/Sculpting/sculpted-housing.firmament):

```firmament
SculptState CrownRaised {
  Input: Base
  OffsetRegion {
    Target: HousingCrown
    Offset: 6mm
    Region: [60mm, 40mm]
    InfluenceEnvelope: [-50mm, -40mm, 20mm, 50mm, 40mm, 26mm]
    Boundary: G0
  }
  MayModify: [HousingCrown, CrownTransitionZone]
  Preserve: [BottomMountingInterface, MountingHolePattern, OuterFootprintBoundary]
  Require: [ClosedManifold, OrientationConsistency, NoSelfIntersection]
}
```

`MayModify` grants authority; `Preserve` requires semantic identity and the declared geometry fingerprint to survive; `Require` is a postcondition on the result. They are deliberately different contracts. The influence envelope is a conservative axis-aligned volume, not a general spatial-logic language.

`Region` is ordered `[width, depth]` and bounds the raised crown plateau. The larger influence envelope must also contain the authorized G0 transition zone; in the flagship it covers the full footprint above `z=20`.

The accepted operation records reads, preserved/replaced/introduced/removed entities, the authorized domain, correspondence, and validation evidence in `GeometricDelta`. `aetheris inspect model.firmament --json` reports every state. `aetheris build model.firmament --json` also writes a sibling `.delta.json` artifact.

`build` performs export preflight and the rational-surface product-boundary guard; it does not report an independent STEP reimport. Run `aetheris analyze result.step --json` after building to exercise the production importer and report the reconstructed topology, surface inventory, and bounds.

## Patch replacement

Use normal engineering features for normal CAD. `SurfacePatch` and `ReplaceRegion` are advanced sculpting tools for geometry that exact engineering features cannot express. The canonical witness is [`surf-x1-freeform-housing.firmament`](../../../fixtures/Canonical/Sculpting/surf-x1-freeform-housing.firmament).

```firmament
SurfacePatch CrownPatch {
  Degree: [3, 3]
  Domain: [0, 1, 0, 1]
  KnotsU: [0, 0, 0, 0, 0.3333333333333333, 0.6666666666666666, 1, 1, 1, 1]
  KnotsV: [0, 0, 0, 0, 0.3333333333333333, 0.6666666666666666, 1, 1, 1, 1]
  ControlRow: [[-30mm, -20mm, 20mm], ...]
  # Six rows of six finite control points in the complete fixture.
  Boundary South { Existing: CrownBoundarySouth
    Continuity: G0 }
  Boundary East { Existing: CrownBoundaryEast
    Continuity: G1 }
  Boundary North { Existing: CrownBoundaryNorth
    Continuity: G0 }
  Boundary West { Existing: CrownBoundaryWest
    Continuity: G1 }
}

SculptState FreeformCrown {
  Input: Base
  ReplaceRegion {
    Target: HousingCrown
    Patch: CrownPatch
    InfluenceEnvelope: [-30mm, -20mm, 20mm, 30mm, 20mm, 28mm]
  }
  MayModify: [HousingCrown, CrownTransitionZone]
  Preserve: [BottomMountingInterface, MountingHolePattern, OuterFootprintBoundary, SideWallsLower]
  Require: [ClosedManifold, OrientationConsistency, NoSelfIntersection]
}
```

The public patch carries degree, rectangular control net, expanded nondecreasing knots, stable `[uMin,uMax] x [vMin,vMax]` domain, one outer loop, four explicit old-boundary correspondences, per-edge G0/G1 contracts, orientation, and export class. It has no weights field. `inspect --json` reports this metadata without dumping the control net.

G0 compares 33 deterministic samples to the exact preserved boundary line. G1 additionally compares patch tangent planes to the planar frame and reports the maximum angular error. The flagship requires G1 on east/west and G0 on north/south. Accepted patch edges and vertices are shared BRep topology, not merely nearby geometry.

## X1a trim closure

The canonical trimmed witness is [`surf-x1a-trimmed-freeform-housing.firmament`](../../../fixtures/Canonical/Sculpting/surf-x1a-trimmed-freeform-housing.firmament). Its non-rational patch spans the full top, owns one outer loop and four circular inner loops, and leaves the four cylindrical hole walls as preserved neighbors. The outer spline edges come from four qualified Plane/non-rational-B-spline boundary intersections rather than four unrelated duplicate curves.

A pcurve is the same trim edge expressed in one face's `(u,v)` coordinates. It is essential because a 3D curve alone does not say how it bounds a parameterized surface. A shared edge therefore has one topological edge and one 3D curve, but two face-local pcurves—one on each adjacent support. Aetheris independently samples `Surface(pcurve(t))` against `Curve3D(t)`, checks parameter domains and orientation, and blocks export with `surf-pcurve-invalid` on disagreement. AP242 export uses `SURFACE_CURVE` and `PCURVE`, not metadata-only trim hints.

The qualified intersection matrix is intentionally narrow:

| Pair | Qualified result |
|---|---|
| Plane / Plane | Exact line for transverse planes; explicit no-intersection and coincident-region classification |
| Plane / Cylinder | Exact circle when the plane is normal to the cylinder axis |
| Plane / non-rational B-spline | Exact clamped boundary isoparametric B-spline curve |
| Cylinder / non-rational B-spline | Pcurve generation is qualified for an existing shared circle; general intersection discovery is deferred |
| non-rational B-spline / non-rational B-spline | Deferred |

Multiple branches require a seed/reference boundary. Admissibility, score, and tie-breaking go through deterministic utility scoring; an unseeded ambiguous result fails instead of selecting the kernel's first curve.

`TrimRegion` restricts an existing non-rational support. Bounded support extension distinguishes exact analytic continuation for Plane/Cylinder/Cone from degree-3-or-lower endpoint-tangent continuation for a non-self-intersecting non-rational B-spline. Extension is limited to 25% of the original span per side, reports the old/new domain and boundary continuity law, and does not enlarge the final solid outside the authorized trim. Larger or unstable requests fail with `surf-extension-unsupported`.

The advanced imported route first imports a STEP body, selects exactly one `FaceGeometryBinding.SourceStepEntityId`, and grafts the new support onto that current face. It retains the imported topology object, vertices, edge curves, neighboring face bindings, and neighboring source entity IDs. The graft then rebuilds and validates pcurves. This is a bounded `ADVANCED_FACE` route, not arbitrary dumb-solid editing or reconstruction into native primitives.

Imported rational surfaces follow the strict normalized re-export policy: Aetheris does not pass foreign rational product surfaces through a newly authoritative STEP merely because they were untouched. They must first normalize to an exact analytic or supported non-rational representation; otherwise import/materialization or export blocks explicitly. Newly authored replacement geometry is always subject to the same no-rational-product boundary. The canonical X1a import/replacement witness contains zero rational surfaces before and after replacement.

The advanced API sequence is:

```csharp
var imported = Step242Importer.ImportBody(stepText).Value;
var adopted = ImportedFaceRegionReplacer.AdoptImportedBody(baseState, imported, "ImportedBaseStep");
var result = ImportedFaceRegionReplacer.Apply(adopted, sourceAdvancedFaceId, patch, "ImportedTrimmedCrown");
```

`sourceAdvancedFaceId` must resolve to exactly one current imported face. Reusing it after replacement fails with `surf-selector-target-replaced`, even though the original STEP entity ID remains on the successor binding as inspectable provenance.

The X1a `BodyState` also carries explicit `PersistentGeometryAssociation` entries. The bottom datum, hole-diameter/position PMI, and `BottomMountingInterface` bind to current face IDs. STEP export emits AP242 `GEOMETRIC_ITEM_SPECIFIC_USAGE`; `Step242SemanticPmiInspector` must recover non-empty face associations. Only `Preserved` or explicit `ReplacedBy` correspondence may rebind an association—name matching and nearest-face search are prohibited.

For the canonical artifact, `aetheris analyze result.step --json` reports these associations under `semanticPmi.items[*].geometricFaceEntityIds`. Datum A and the assembly-interface annotation each bind to the bottom face; diameter and position items each bind to all four cylindrical faces. The replacement B-spline face has five loops (one outer plus four inner). The complete body emits 24 `SURFACE_CURVE` and 48 `PCURVE` entities because all 24 shared edges carry two face-local pcurves; the eight crown trim edges account for 16 of those pcurves.

An ordinary safe cylindrical `HoleFeature` can follow replacement on a surviving current-state region. Selectors are resolved against the immediate predecessor. A selector for removed `HousingCrown` fails with `surf-selector-target-replaced` and names `CrownPatch` and the replacing state.

For low/high freeform alternatives, declare two complete `SurfacePatch` values and two sibling `SculptState` blocks whose `Input` is the same base state. Do not derive the high version from the accepted low version or edit an accepted control net in place. A model has one `Output`; select the sibling to build there, or keep separate small model files when both STEP variants are release artifacts.

## Judged blends

Use `BlendBoundary` when the admitted housing crown must transition into its preserved planar top shoulder under an explicit continuity and quality policy. The canonical witness is [`surf-x2-judged-housing.firmament`](../../../fixtures/Canonical/Sculpting/surf-x2-judged-housing.firmament).

```firmament
SculptState JudgedCrown {
  Input: Base
  BlendBoundary {
    Between: [HousingCrown, PlanarTopShoulder]
    Region: CrownTransitionZone
    Preferred: G2
    Minimum: G2
    RegionSize: [80mm, 50mm]
    Height: 8mm
    MaximumDegree: 10
    Policy: StandardBlendJudgment
    InfluenceEnvelope: [-40mm, -25mm, 20mm, 40mm, 25mm, 28mm]
  }
  MayModify: [HousingCrown, CrownTransitionZone]
  Preserve: [BottomMountingInterface, MountingHolePattern, OuterFootprintBoundary, SideWallsLower]
  Require: [ClosedManifold, OrientationConsistency, NoSelfIntersection]
}
```

The qualified candidates are tensor-product polynomial Bézier patches

```text
z(u,v) = baseZ + height * g_m(u) * g_m(v)
g_m(t) = 4^m [t(1-t)]^m
```

with edge-vanishing orders `m=2,3,4,5`. They are genuinely different curvature distributions and materialize as degrees 4, 6, 8, and 10 with 25, 49, 81, and 121 control points. `m=2` is G1 but not G2; `m>=3` has zero first and second transverse derivatives at all four shoulder boundaries.

Aetheris' bounded G2 blend contract is precise: boundary positions coincide, tangent planes coincide, and the transition's transverse normal curvature equals the planar shoulder's zero normal curvature. Exact polynomial first and second jets are evaluated at 33 deterministic parameters per side. This formulation does not claim principal-direction matching, arbitrary cross-boundary reparameterization, or general G2 between unrelated supports.

Candidate processing is strictly ordered:

```text
construct -> normalize to non-rational B-spline -> validate trim/BRep/pcurves
          -> validate continuity/locality/preservation -> score -> select -> ReplaceRegion
```

An invalid candidate never receives utility. The standard policy scores only eligible candidates with documented weights: bending fairness `0.40`, mean-curvature variation `0.30`, changed-area compactness `0.20`, and materialized control-point complexity `0.10`. Bending fairness is the deterministic 25×25 quadrature of `integral(k1^2+k2^2)dA`; curvature variation sums adjacent mean-curvature changes on the same grid. Considerations are min/max normalized within the canonical candidate set and clamped to `[0,1]`. Highest composite utility wins; ties use lower actual control-point count, then ordinal `CandidateId`.

`Preferred: G2, Minimum: G1` explicitly permits fallback. `Minimum: G2` never does. `MaximumDegree` is a hard representation gate, not a scoring preference. `UseCandidate: PowerM4Degree8` may override policy only when that candidate is eligible for the active continuity request. JSON build/inspect output and the sibling `.delta.json` retain the policy ID, candidate-set ID, rejected and eligible candidates, boundary evidence, considerations, score, selected ID, and whether selection was overridden.

This utility judgment is a repeatable engineering selector, not proof of aesthetic superiority. Review highlight flow, unexpected flat spots, curvature bumps, creases, symmetry, locality, and mounting-interface preservation in a capable STEP viewer before aesthetic approval.

## X3b persistent SectionChain sculpting

The bounded additive form is:

```firmament
SculptState GripAdded {
  Input: Base
  AddSectionChain Grip {
    Chain: GripChain
    Support: HousingSideEast
    Terminal: Attach
    InfluenceEnvelope: [40mm, -20mm, 0mm, 100mm, 20mm, 20mm]
  }
  MayModify: [HousingSideEast]
  Preserve: [BottomMountingInterface, MountingHolePattern]
  Require: [ClosedManifold, OrientationConsistency, NoSelfIntersection]
}
```

In sculpting sources, the qualified compact chain form contains ordered `Station` blocks with +X `Origin` and rectangular `Size`; the first additive station is support-relative. The complete canonical fixture has five changing stations. `RemoveSectionChain` instead declares `Supports: [HousingSideWest, HousingSideEast]` and uses absolute monotonically increasing X stations for the through-duct corridor.

Support identity is semantic. Deleting or replacing it does not trigger nearest-face discovery; replay fails with `bodystate-operation-support-missing`. A wider housing keeps `HousingSideEast`, so the relative additive attachment translates deterministically when its authorized envelope still contains the result. Preservation and locality are rechecked on every replay. A safe `HoleFeature` after the admitted additive lane reconstructs the retained chain rather than erasing it.

## Guarantees and evidence

The housing lane verifies:

- exact semantic preservation of the bottom mounting interface, mounting-hole centers/axes/diameters, and lower footprint;
- exact analytic equality below the crown boundary, with maximum outside-domain deviation reported as zero;
- G0 reconnection through four analytic transition planes;
- BRep binding/preflight validity, edge-incidence enclosure, and orientation consistency before commit;
- failure atomicity: rejected operations never produce an accepted output state;
- STEP reimport and a post-serialization rational-surface scan.

`NoSelfIntersection` is a certified bounded guarantee for the admitted rectangular crown construction. It is not advertised as a universal intersection theorem.

## Product surface boundary

**Aetheris does not use NURBS as its universal surface abstraction.**

Internal algorithms may temporarily use rational spline mathematics, but exported product geometry must normalize to analytic or non-rational forms. The export order is exact analytic surface, exact or explicitly bounded non-rational B-spline, then a blocking diagnostic. Arbitrary rational NURBS fallback is prohibited. The diagnostic is `surf-surface-export-normalization-failed`. The [native ellipsoid primitive](geometry.md) has a separate exact rational STEP projection; this is not a freeform sculpting fallback.

The base housing emits only `PLANE` and `CYLINDRICAL_SURFACE`. The patch-replacement example adds one `B_SPLINE_SURFACE_WITH_KNOTS` with no rational complex entity. A final STEP scan must report `RationalNURBS = 0`; otherwise export fails.

> Non-rational B-spline surfaces are an advanced product representation used only when exact analytic geometry is insufficient.

> Rational NURBS remain an internal computational mechanism only. They are never a product-boundary fallback.

## Current limits

The admitted blend materializer is limited to one rectangular housing crown transitioning to its coplanar analytic shoulder through the exact polynomial family above. It does not provide arbitrary intersection networks, general Plane/Cylinder or Cylinder/Cylinder blends, general Cylinder/B-spline or B-spline/B-spline discovery, arbitrary nested islands, variable blend laws, a free control-net optimizer, N-way junctions, Shell, Draft, or arbitrary patch networks. [SectionChain](section-chains.md) BodyState composition is limited to the documented planar east attachment and west-to-east through-duct lanes. Existing exact Fillet and Chamfer authoring and materializers are unchanged: a fillet is conceptually a constrained blend specialization, while a planar chamfer should remain planar rather than being forced through freeform machinery.
