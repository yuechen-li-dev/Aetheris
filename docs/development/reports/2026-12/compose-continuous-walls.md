# Compose walls that run whole through section levels

Groundwork for cut 2 of retiring the box-hole boolean (see `release-2.1.0-gate.md`). A Compose body was split at
every section level, even where nothing changes there. A box side was two faces wherever a counterbore floor or a
pocket floor sat. That splitting comes from how the section stack is built, not from the part, and it got in the way
downstream: rounding every edge refused such bodies, PMI on a side named two faces, and drill mouths met seams that
were not there in the design.

## Construction

- **Walls run whole through levels.** A wall whose curve is the same in consecutive slabs is one face over all of them,
  provided no cap uses its edge at the level between. Planar and curved walls are treated alike.
  - Vertical edges are cut at every level where a wall ending on them starts or stops (variable-section intervals
    included), so the walls on either side share the pieces.
  - Not applied to drafted stacks or stacks with a roof.
- **One face per hole wall.** A Compose hole's circle is one full-circle segment, so its wall is one cylindrical (or
  conical) face with one seam, not four quarter faces. This is the convention the box-hole route already used.
  - Volume checks now set the segment budget per quarter turn (`DisplayTessellationOptions.SegmentsPerQuarterTurn`).
    The budget used to be per face, so a seamed wall would have been sampled four times more coarsely than its
    quarters were, and the bounded volume checks would have missed their tolerance.
  - `BrepSplitFaceMerge` leaves two seamed walls stacked on a circle as two faces, and still merges the rest of the
    body. Merging them would make the circle a loop of its own; before this, the whole pass gave up.
  - A Selection's `Entry` on a seamed hole is one closed edge, and is admitted as a closed loop.
- **`end: Blind(d)`** is read like `end: Blind d`.
- **Flat-floored blind holes.** `Hole<Shaft> { end: Blind d; termination: Flat }` entering the top is a prism from the
  floor up. A flat floor anywhere else is refused with `compose-flat-blind-hole-unsupported`.
- **`Require` on a Compose hole.** A semantic constraint such as `Actual: Mount.Diameter` reads the diameter of a Hole
  declared in a Modify of the Compose, so `HoleDiameter { From: <Require> }` projects onto Compose holes.

## Readers made general enough for these bodies

- **Prism volume** (`ExactVerticalLineArcPrismSectionIntegration`):
  - A side wall may span several levels. The section between two levels is traced from the bottom edges of every
    wall spanning it, joined where they meet in plan.
  - A vertical face that is not an extrusion of its bottom edges makes the recognizer decline, and the body falls to
    the boundary integral.
  - A bottom edge may be split where the top one is not.
- **Rectangular plate** (`BrepRectangularPlateQuery`): a hole's wall may be one seamed face or several faces of one
  cylinder that together go once around. `RectangularPlateHole.Walls` lists them, and drawing PMI matches any of them.
- **Exact bounds**: `Assert Bounds` measures any body bounded by planes, cylinders and cones from its line and
  circular-arc edges (`ExactRuledBoundaryEdgeExtrema`).

## Behaviour that changed

- Hole walls: one face per hole (and one cone per countersink) instead of four. Hole wall PMI names one face, and
  feature reports count one cylindrical and one conical face.
- Fewer faces on Compose bodies whose walls pass section levels:
  - boss-and-pocket block: 17 faces (was 32);
  - standard-library flanged adapter: 15 faces (was 42);
  - tray-concept mold check: 16 draft-short walls (was 24);
  - CTC-01 X4 blockout: 4 hole-wall faces (was 32);
  - the Helios rim-finish task: 22 faces (was 34).

  - CTC-01: 105 faces and 190 vertices (was 113 and 206; the NIST original has 117 and 206, splitting every cylinder
    in two).
- PMI on a side that passes a level names one face.
- `pocket-split-face` now rounds every edge; it used to be refused.
- `fixtures/Invalid/ProfileComposition/construction-plane-blind-drill-mouth-crosses-slab` now builds. Its two slabs
  share one outline, so the mouth meets no seam. It moved to `valid/` as `construction-plane-blind-drill-mouth-at-merged-slab`.
  The two tests of a mouth split across a coplanar seam were rewritten as one test: a mouth across that level opens
  one whole side.

## Corpus

1,741 `.firmament` files in Aetheris and the Helios fixtures were built before and after. Two that were refused now
build (the two above). None that built is now refused.

## Box with holes on Compose

`FirmamentV2Parser.LowerBoxHolesToCompose` builds a size-based `Box`, plus `Modify` blocks that only cut top holes,
as `Compose { Base }`.

- **Offsets.** The Box is blanked in place and the construction is added before the model's closing brace, so every
  authored span keeps its offset.
- **Validation.** The authored document is still what gets parsed and validated: a Box document that its own binder
  refuses keeps that refusal. Analysis, inspection and Forge read the Box document unchanged.

What the Compose result now does in the Box's terms:

- **Faces.** The Box's six bounding faces are `BoxFace` and are named `face(+X)` … `face(-Z)`. `face(+Z)` keeps the
  pick frame that click placement uses.
- **Edges.** The twelve Box edges are `BoxEdge` and can be selected for single-edge finishes. Rims of the generated
  outline and of holes are not offered.
- **Holes.** Each hole belongs to `Box.H`, which carries the hole's source span, so source maps and Selections work as
  before.
- **Receipts.** The Box's own `Base` receipt is dropped, so feature accounting counts holes only.
- **Breakouts.** A hole whose opening reaches a side (where the source states the numbers) keeps the box-hole route,
  which builds breakouts and explains them in the Box's terms.

Compose changes made along the way:

- `end: Blind(d)` is read like `end: Blind d`.
- Blind drills take hole-wall PMI. They didn't before: the record was validated, then dropped from the STEP.
- Openings need at least 0.01 mm of material between them (the box-hole route's rule).
- A countersink's shaft is one wall below its cone.

Behaviour that changed for Box documents:

- Hole walls have two fewer vertices (lessons 1 and 5 say 10).
- STEP PMI records are named `diameter:hole:Base.Mount`; they were `diameter:Base.Mount`.
- `ExportedFeatureKind` is `line-arc-profile-composition`.
- A blind drill point next to a through hole builds; it used to be refused.
- A blind hole's wall-diameter callout now exports; it used to be refused.

Admission is checked twice. It first reads the source as written; Statics, Templates and Box sizes given by
expressions pass through, because the Box's size text is copied into the outline. If that fails, it reads the
canonical expansion, where Series, Functions, Mirrored and radial patterns and Feature calls have become plain holes.
An expansion that leaves a toleranced value symbolic is not admitted. Neither is a derived record that introduces a
tolerance (`a with { d: 8mm tol 0.2mm }`), because the Compose build does not carry it yet. Hole spans come from the
authored document, so a hole made by a Feature call is attributed to that call. Compose also refuses top drills
closer than 0.01 mm, as the box-hole route did.

A Box the binder resolves is the third case: its size comes from Concept `Bounds:`, or its holes from a Pattern over
Concept points. Its bound document rebuilds it: the Box and its Modify blocks are blanked in place and written out
again, the Box as the Compose and each hole with its resolved center. A hole a Pattern made, `Mounts[2]`, is built
as `Mounts__2` and still answers as `Mounts[2]`. This path takes only bound Modify blocks that hold holes alone (no
finish, region or perforation, including one returned by a called Feature), top holes through or blind, and no
breakouts. It skips Templates that expose or require anything.

## Top-rim finishes

A Box whose Modify block holds one `EdgeFinish` on its top boundary (`face: +Z; target: Boundary`, chamfer or fillet)
beside its holes is lowered too. The finish stays where the author wrote it: Compose reads `target: Boundary` on a
cap as the rim of the Base's outline, so no rewrite is needed and its span is the author's. The bound path writes the
finish out after the holes. Three changes made this work:

- A host-boundary chamfer on a Compose with holes now goes through the section-stack planner (it used to be refused
  as `ComposedBoundaryRebuildUnsupported`). Fillets already did.
- A hole passing unchanged through the chamfer's variable interval joins the wall below it: one face, not two split
  at the chamfer's floor. The same rule keeps a countersink's cone one face across levels (a counterbore floor, the
  chamfer's floor); a cone never joins its cylindrical shaft.
- Rim-finish diagnostics are located in the author's text. The Compose builds from an adapter of the model body, so
  its spans were off by the model header and presented at line 1. A collision is located at the named hole, other
  failures at the finish. Built-route errors present as `fatal`, like every other build diagnostic.

The Compose route returns before the build's DFM check (`FirmamentV2DfmEnforcement`), and that check reads holes from
Modify blocks, so a lowered Box is now checked against its authored document first. No lowered corpus document has a
CNC policy today (the policy families are Templates, which are not lowered yet), so this is a guard, not a fix.

Topology is the old route's: the d05 fillet plate is 11 faces and 5 cylinders, the counterbore plate 14 and 7, the
countersink plate 12 for both finishes. Faces are named as Compose names them: `FilletSurface` for a round, the
finish's `Side(...)` faces for a chamfer, `HoleCountersinkWallFace` for a cone, and a counterbore's entry is its
`HoleCounterboreMouthLoop`. Tests that read the old route's `Combined` report now read the Compose result and an
independent fine-segment volume. Lowercase cut spellings (`hole<shaft>`) are admitted by the bound path.

## Templates, Expose structs and the rest

A Template that exposes or requires values, and a Struct that exposes a Concept's members, are bound per
specialization, and the Concept IR reads their Box and Modify from the source, so they are not rewritten in place.
Their Compose is a model of its own, built from the bound document (`BoundBoxHolesConstruction`), with the authored
Pmi block carried over; the authored document stays what is validated and what answers for Concepts, `Require` and
DFM. The PMI parity check holds the carried block to what the document admitted. The same standalone model takes:

- the compatibility spelling (`model`, `solid stock: Box`, `modify`, `units mm`), which binds to the same document.
  Its `end: depth d` is a flat floor (a V2 blind shaft has a drill point unless it says `termination: Flat`), and
  the Compose is told so. A compatibility file with a `pmi` block keeps its route: those records name their
  targets in that spelling. Overlapping top holes are refused as `ComposeShaftIntersectsExistingCavity` at the
  second hole (they were `firmament-v2-semantic-hole-overlap`);
- a Pattern at model level over Concept points, which the binder files under the Box's Modify;
- a Box inside a model's only Template (`Model M { Template<> Struct P { Box … } … }`).

Other routes that built a holed Box stock through the box-hole builder now build it as Compose:

- `target: AllEdges` rounding builds the body before rounding the way the export does, so a holed Box is rounded as
  its Compose.
- Ribs on a holed (and rim-finished) Box: the rib network attaches to the Compose stock.
- An inline-STEP hole replacement rebuilds its `HostSize` host as a holed Compose.

Coverage: of the 136 box-hole documents, a tracer on `BuildComposition` over the whole set fired for one,
`Perforation/flat-hex-panel` (a planar perforation, gate item 2.12). Three are rejection fixtures that are refused
as before (`combined-fillet-hole-intersection`, `series-trigonometry`, `legacy-datum-reference`).

Gate item 2.1 is done.

## Perforations and the library cube (gate 2.12)

- A planar perforation on a Box is a holed Compose: the layout planner places the openings as before (and still
  proves clearance), and each opening is a through drill from the top named `Opening__i`. The report and the
  `material:perforation:<Panel.Vent.RowR.ColC>:wall` descendants are unchanged; each now points at one seamed wall.
- `standard_library/cube_with_cylindrical_hole` (the V1 library part) is built from Firmament source as a holed
  Box, centred on the origin as before, in `FirmamentLibraryParts`. StandardLibrary keeps HexBolt only: it cannot
  build through Firmament, which references it. Its 20 mm cube now has 7 faces (one bore wall).

With these, no document in the corpus reaches `BuildComposition` through a Box with top holes.

## Side holes and blind countersinks (gate 2.13)

- The controlled side hole (`region sideHole on face(+X) { cut Cylinder { radius: r; through: face(-X) } }`) builds
  as an Extrude of the box outline with `Hole<Shaft>` on the outline's +X side, `End: ThroughAll`, in the same
  centred frame. All seven buildable fixtures in `Regression/Region` give the same hole axis, radius and box. The
  result now carries its runtime body.
- Compose takes a blind countersink entering the top with `End: Blind d; Termination: Flat`: a flat floor `d` below
  the entry. The compatibility `hole<countersink> … end: depth d` lowers to it.

A trace of `BuildComposition` over all 1838 fixtures fires for none.

## Concept-point Patterns and plane through holes (gate 2.9, 2.10)

- A Modify on a Compose takes `Pattern P { Source: Design.Points; <one Hole whose center is Item> }` (or a Feature
  call returning one): one Hole per point, named `P__i`, centred at the point's X and Y in the model frame. More than
  one element is refused as `firmament-pattern-element-type-mismatch`. Feature accounting demands every `P__i`.
- `Hole<Shaft> { From: <Construction Plane>; Center; Diameter; End: ThroughAll }` is a planar-face through hole: its
  mouth is the plane's center point, its axis the plane normal (into the material), and its entry the one planar face
  the mouth lies on, facing against that normal. A Box's from-plane through shaft lowers to it in place; a standalone
  lowering (Templates, compatibility) has no plane to drill from and keeps its route. The hole report names
  `from(<plane>)`. The profile-extrusion route that builds such a Compose now also receipts its Base.

## The last four (before 2.16)

A trace of the box-hole routes (`SemanticHoleBody`, `AirHoleSimpleShaft`, `AirHoleComposite`, `ThroughHoleRecipe`,
`HoleRecovery`, `CirBrep`) over all 1838 fixtures found four documents. All now lower:

- a compatibility variant solid (`solid wider: base with { … }`): the Box is the one the Modify cuts;
- `side-drill`: a blind shaft from a square Construction Plane (`End: ShaftDepth(d); Termination: DrillPoint`),
  same axis and depth as before;
- `angled-drill`: an oblique plane drill, refused before and now refused by Compose with its reason
  (`compose-inclined-blind-drill: The tool must enter one exposed planar face square to its mouth`);
- compatibility PMI made only of `diameter` and `datum` records carries over as `HoleDiameter` and `Datum`. Its STEP
  record is `diameter:hole:base.mount`, as for every Compose hole (was `diameter:base.mount`).

