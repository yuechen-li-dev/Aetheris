# Editing holes in imported STEP parts

For chamfers and fillets, see [edge finishes on imported STEP](#edge-finishes-on-imported-step).

On one pinned STEP solid you can move, resize, fill or drill isolated round
through holes, counterbores, countersinks and flat-bottom blind holes. The imported body remains the source of the stock and trims.
Each edit changes only its local openings and walls.

In Helios, open **Graph** and click a bore wall, shoulder, taper or flat floor, or choose a measured diameter
and center from the imported part. Drag the ring or enter the center in model
coordinates. Change the diameter to resize, or choose **Remove hole** to fill
the entire opening. To drill a new hole, choose a tool, then click a flat face.
Set **Hole type** and **End** before applying. Blind depth is measured from
that face to the flat floor and includes the depth of any recess.
The preview checks the edited body before **Apply** commits one undoable change.
Wall distance measures the nearest other trim across the two openings when
their curves are supported. It does not measure internal walls or establish
a minimum machining thickness.

For example, this declaration drills from face #88 of the pinned Plate A
example, with the STEP bound as `part`. Face numbers belong to that file.

```firmament
Modify part {
    Hole<Shaft> Bore1 {
        on: part.Face("#88")
        center: Point3(-18mm, -10mm, 9mm)
        diameter: 6mm
        end: ThroughAll
        clearance: 0.1mm
    }
}
```

The compiler looks inward for a unique parallel exit. Both opening disks must
clear the trimmed face boundaries. An ambiguous exit, an intervening surface
or an unproved clearance blocks the operation. The clearance is a local guard
in millimetres and must exceed the import uncertainty.


## Counterbores, countersinks and blind ends

Use `Hole<Counterbore>` with `counterboreDiameter` and `counterboreDepth`,
or `Hole<Countersink>` with `countersinkDiameter` and the full included
`countersinkAngle` in degrees. All three hole types accept `end: ThroughAll`
or `end: Blind(7mm)` with `termination: Flat`. For example, this is an
alternative to the previous drill on Plate A.

```firmament
Modify part {
    Hole<Counterbore> Seat {
        on: part.Face("#88")
        center: Point3(-18mm, -10mm, 9mm)
        diameter: 6mm
        counterboreDiameter: 10mm
        counterboreDepth: 3mm
        end: Blind(7mm)
        termination: Flat
    }
}
```

This leaves 4 mm of straight shaft and 4 mm of stock under the floor.
The compiler checks the whole stock column at the widest diameter. A nearby
feature below the floor can therefore block an otherwise feasible shallow cut.

To revise an existing compound opening, Helios emits `Recognize` with a
`Region` of `kind: Bore` listing all its original `stepFaceEntities`,
then a bounded `Remove`, then a new `Modify` in the same transaction.
Filling the cavity omits the new cut. The kernel checks the entire connected
chain again at removal. Partial groups, including a shaft without its shoulder,
are refused. Source annotations that would lose their target can block removal.
Recess measurements are exported as diameter and axial depth. The angle
remains in the conical geometry and Firmament source.

## Moving an existing plain through hole

The executable golden source is
[`ctc01-hole-move.firmament`](../../../fixtures/Regression/InlineStep/production/ctc01-hole-move.firmament).
It moves a Ø25 mm hole on NIST CTC-01 from (-160,45) to (-130,45) mm, through the
same Z=-50..0 mm material column.

```firmament
Model Revision {
    units: mm
    InlineStep Source {
        path: "ctc01.stp"
        textSha256: "341cea888fb316673ed683e59391c11b4f96cff2542d9387e135f06682dbd745"
        importTolerance: 0.01mm
        geometryOnly: true
    }
    Recognize Source {
        Region MountHole {
            kind: HoleShaft
            stepFaceEntities: ["#764", "#765"]
            evidence: { radius: 12.5mm; through: true }
        }
    }
    Replace Source.MountHole with Hole<Shaft> MountHole {
        on: Source.Face(98)
        center: Point3(-130mm, 45mm, 0mm)
        diameter: 25mm
        end: ThroughAll
        within: {
            min: Point3(-175mm, 30mm, -50mm)
            max: Point3(-115mm, 60mm, 0mm)
        }
    }
}
```

Put the unmodified CTC-01 STEP beside this example as `ctc01.stp`, or use the
repository fixture's relative path. Prefer `aetheris lock revision.firmament` to
generate a dependency receipt, then omit the source hash field. For a source-only
specimen, choose exactly one explicit pin:

- `sha256` checks exact file bytes. Obtain it with PowerShell
  `Get-FileHash file.stp -Algorithm SHA256`.
- `textSha256` checks decoded source text encoded as UTF-8 with CRLF/CR converted
  to LF. No other whitespace or characters are changed. The fixture uses this
  explicit mode because Git stores the corpus as LF while older Windows worktrees
  can contain CRLF. Import still consumes the original text; no file is rewritten.

There is no fallback between these modes. Build JSON records the chosen hash kind
and actual input byte hash (UTF-8 resource hash for browser snapshots). Re-inspect
entity selectors before intentionally updating a pin after an upstream revision.

## Discover, name and plan a revision

Agents do not need to author BRep ordinals or guess edit bounds. Start with the
actual imported geometry:

```shell
aetheris imported-features inspect ctc01.stp --import-tolerance .01 --json
```

The report is explicitly `InspectionOnly`. It returns measured cylindrical groups,
original STEP wall entities, axis, diameter, and, when proved, through-depth,
entry/exit faces and center. `Recognized` means the bounded through-hole proof
passed. `CanPlan` additionally requires import qualification; it does **not**
certify a new destination. Unsupported groups carry rejection reasons. Strict
.001 mm inspection of CTC-01 still reports measurements but blocks planning.
No original design history or manufacturing process is inferred.

Select one candidate using these facts, then pass its exact ID. For the pinned
CTC-01 source, the upper-left diameter-25 hole has this ID:

```shell
aetheris imported-features plan ctc01.stp --candidate "through-hole:step-764+765" --as MountHole --offset 290 0 --import-tolerance .01 --source-out artifacts/local/imported-features/revision.firmament --json
aetheris validate artifacts/local/imported-features/revision.firmament --json
aetheris build artifacts/local/imported-features/revision.firmament --output artifacts/local/imported-features/revised.step --json
```

`--offset du dv` uses the radial coordinates of the proved upper opening:
YZ for X-axis holes, XZ for Y-axis holes, and XY for Z-axis holes;
`--to x y z` supplies an absolute Point3 instead. All numbers are millimetres.
Use `--remove` instead of either placement mode to fill the selected hole.
Exactly one of `--offset`, `--to`, or `--remove` is required. `--clearance` defaults to .1 mm and must
exceed import uncertainty. The plan qualifies its generated source through normal
build admission before committing outputs; a refused plan leaves no new source file.

`--as MountHole` names the existing `Region` and replacement feature. There is no
additional Firmament `as` grammar. The emitted declaration is:

```firmament
Recognize Source {
    Region MountHole {
        kind: HoleShaft
        candidate: "through-hole:step-764+765"
    }
}
```

`candidate` is mutually exclusive with `faces` and `stepFaceEntities`. Candidate
IDs are stable within the pinned source, not across arbitrary STEP re-exports or
entity renumbering. A missing or unsupported candidate rejects; the compiler never
chooses a nearby hole. CLI planning writes `firmament.lock.toml` alongside the
hash-free revision source, and qualifies that saved source through the normal
compiler before reporting success. Previous source/lock files are restored on a
qualification failure. An existing receipt for another root rejects. Re-inspect
and review a changed STEP in a new revision/project; a lock update cannot rebind
surgery selections. The SDK source-only `PlanMove` result retains its explicit
`textSha256` pin for compatibility and immutable resource planning.

New in-plane positions use a **0.1 mm authoring grid**, midpoint ties away
from zero. Safety bounds round outward. Imported diameters and support stations
remain source-derived: a 6.35 mm hole stays 6.35 mm, and a plate thickness does
not move to a different plane merely to remove floating-point noise from source.
Generated source uses `Source.MountHole.diameter`, `.entry.Y`, `.exit.Y`, and
`.center.Y` for FTC-09, whose thickness runs along Y. The plan records
`authoringIncrementMillimetres: 0.1` for newly authored move coordinates.

Inside imported `Replace` and `Remove` field expressions, a proved named region
exposes `diameter`, `depth` (Length), `center`, `entry`, `exit` (Point3), and their
`.X`, `.Y`, `.Z` components (Length). Entry is the maximum principal-axis station;
exit is the minimum. These facts bind directly through the unified AST against
the pinned source. They are currently local to these imported edit fields;
arbitrary Static/Concept expressions cannot yet consume them. Unknown facts reject.

The numerical `importTolerance` keeps its own precision. It is distinct from
manufacturing tolerance; the authoring grid creates no `tol` requirement and does
not round retained STEP geometry. An off-plane move rejects. For a resize, keep the evidence
at the original diameter and set the new `diameter` on the replacement.
The destination envelope must contain the entire new radius plus clearance.
A retained source size blocks resizing.

The CTC-01 generator retains its named `Concept Struct` Point3; destination bounds reference
its `.X` and `.Y` components. Editing that one point moves the requested hole and
reruns clearance checks without duplicating coordinates. The executable
[recovered fixture](../../../fixtures/Regression/InlineStep/production/ctc01-recovered-hole-move.firmament)
moves the hole across the central boss to (130,45) mm without editing the boss.

The .NET SDK exposes the same path through `FirmamentImportedFeatures.Inspect`
and `PlanMove`/`PlanRemove`. Snapshot planning uses the immutable inspected resource text;
file-backed planning rechecks the pin through the ordinary loader. Pass
`geometryOnly: true` to either to leave the source annotations out.

## What the fields mean

`stepFaceEntities` selects original STEP entity IDs. `faces` is the historical
sequential face-number alternative; the two number spaces are not interchangeable.
Select the complete cylindrical wall group, including legitimate split half-walls.
Recognition proves that the group has complete circular openings on two parallel
planar supports and is an inward through-void. An authored kind, confidence or
evidence label cannot override failed geometry checks.

The `evidence` of any region is measured on every import and must hold. Besides `HoleShaft`, a region can name faces for an
analysis or a datum with the kinds `Planar`, `Cylindrical` and `FaceSet`: see
[faces of an imported part](fea.md#faces-of-an-imported-part).

`on` selects one of those proved supports. In the pinned CTC-01 source, sequential
face 98 is the plane at Z=0. `center` is a Point3 in imported-body coordinates,
which coincide with Model world coordinates in this single-body workflow. It
must lie on the selected plane. Imported UV origins are not inferred from a Point2.

`within` authorizes the local edit volume. One bounds object must contain both
holes with positive clearance and span the support planes. Alternatively,
`within: [sourceBounds, destinationBounds]` takes exactly two bounds objects,
each `{ min: Point3(...); max: Point3(...) }`. They authorize suppression and
reinsertion separately; no swept movement corridor is edited. Separate regions
currently require provable line/circle support trim boundaries, and the
destination must be inside both material domains, excluding other openings.
An exterior destination cannot manufacture stock. The compiler proves
that no other boundary can interfere. A conservative refusal means the current
planner cannot prove that envelope safe; it is not necessarily a physically
impossible edit. Support faces can extend outside the box: their support surfaces,
outer loops and all unrelated inner loops remain intact.

`importTolerance` is a numeric import/trim qualification budget in mm, **not a
manufacturing tolerance or a `tol` requirement**. It defaults to 0.001 mm. CTC-01's
original polynomial intersection curves deviate about 0.0034 mm from their analytic
supports and the file declares 0.01 mm source accuracy, which the example uses.
Source geometry is not fitted or moved to hide that discrepancy. Export carries
declared distance accuracy rather than claiming native precision for retained
imported geometry.

### Loose edges

Supplier files often hold a few edges that lie further off their surfaces than
the rest. Such an edge does not loosen the whole part, and it does not stop an edit:

- **Each edge has its own gap.** An edge beyond the import tolerance is measured
  against each of its two faces and kept at that gap. Every other edge is still
  held to `importTolerance`.
- **The limit.** The gap may be as large as the accuracy that the file declares, 0.01 mm, or
  one percent of the edge's length up to 0.1 mm, whichever is largest. Edits never
  admit more than 0.1 mm. Past that the edge stays unqualified and edits are refused.
- **An edit cannot add one.** A source edge keeps its gap where its curve still
  bounds the same surface, or where the two moved together. Every edge that the edit
  makes new has to meet `importTolerance`.
- **It is reported.** The import lists the edges that exceed the declared accuracy
  (`tolerant-edges`). A file written from the part declares an accuracy no better
  than its worst gap, because STEP states one accuracy for the whole shape.

## Imported annotations

Every edit keeps the source's semantic PMI: datums, tolerances and dimensions, with
their associations to faces. Requirements on faces the edit does not change are
carried as they are. Those on a changed face are treated by kind:

| Source requirement | The face moved or changed | The face is gone |
|---|---|---|
| Geometric tolerance, note, surface finish | Applies to the face in its new place; warning `firmament-source-pmi-governs-edit` | Refused |
| The face is a datum feature | The datum moves with it; warning `firmament-source-pmi-datum-moved` | Refused |
| Size: a diameter, width, thickness, countersink or depth | Kept if the size is unchanged; otherwise refused with both values | Refused |
| Distance or angle to the face | Kept if it is unchanged; otherwise refused with both values | Refused |
| Anything that cannot be classified, or that also uses construction geometry | Refused | Refused |

A refusal is `pmi-edit-contradicts-source` and names the STEP entity:

```text
Source dimensional size #270 'thickness' states a size that the edit changes:
it was 20.828 mm and would become 22.828 mm.
```

Aetheris does not rewrite a requirement to fit an edit. If the edit is what you
want, release that one requirement and keep the others:

```firmament
InlineStep part {
    path: "supplier.step"
    textSha256: "..."
    releasePmi: ["#270"]
}
```

`releasePmi` takes the STEP entities that the refusals name. It needs a pinned
source, and it does not release a datum that other requirements still refer to.
Restate the released requirement on the exported part. A warning is a request to
check intent: a position tolerance still holds its value, but it now applies
somewhere else. `importedHoleRevision.sourcePmi` and `importedHoleRemoval.sourcePmi`
in build JSON list the affected requirements.

A hole pattern keeps the requirements of each hole while the number of holes and
the layout stay the same. With another count the holes are new, and a tolerance on
the old ones is refused.

`geometryOnly: true` excludes the whole source annotation layer instead, with a
warning. Use it for a file whose annotations cannot be read. The original STEP is
never modified. Graphical annotation layouts are not carried, as in
[unchanged imports](pmi.md#imported-semantic-pmi-and-units).

When the source gives the hole no size, or its annotations are excluded, the new
Hole produces nominal diameter/depth PMI on its new wall faces. Additional supported Firmament PMI can be authored against the revised
bindings. Importing geometry only does not certify, translate or preserve the
vendor's original dimensions, datums or GD&T.

## Admission and reports

Drilling requires one qualified closed oriented body, an isolated principal-axis
(X, Y or Z) hole and parallel planar stock supports. A plain `Replace` retains
the support planes and depth. Drill points, intersecting holes, breakouts,
threads, blended entries, slots, oblique axes and multiple stacked recesses
are outside this workflow. Keep imported edge finishes separate.
An unedited pinned body can still be re-exported.

The operation suppresses the old wall/openings, materializes fresh analytic hole
geometry and reinserts it with fresh topology IDs. Unchanged topology keeps its
identity; a face correspondence map records the revision. Cached construction
geometry is invalidated. Required trim, boundary and STEP roundtrip checks must
pass before success. `validate` and `build` use the same admission path.

CLI build JSON exposes `importedHoleRevision`, including strategy, import accuracy,
annotation exclusion, retired/new walls, preserved entity counts and correspondence.
`inlineStepMigration.residualSurgery` is true for this operation. Syntax diagnostics
and kernel admission failures retain source context.

## FTC-09 move and removal

FTC-09 is a qualified XZ plate at the default 0.001 mm numerical budget.
Inspection finds 25 admitted round through-holes among 59 cylindrical groups;
partial slot walls, countersinks, stepped holes and breakouts remain unsupported.
Separate surface-model faces are not material in the selected closed solid.

```shell
aetheris imported-features inspect ftc09.stp --json
aetheris imported-features plan ftc09.stp --candidate "through-hole:step-1255+1282" --as MountHole --offset 15.09 0.05 --source-out move/revision.firmament --json
aetheris imported-features plan ftc09.stp --candidate "through-hole:step-1255+1282" --as MountHole --remove --source-out remove/revision.firmament --json
```

The first moves the 6.35 mm hole to X=-70, Z=19.1 mm while preserving its Y
support station. The second independently fills that original hole:

```firmament
Remove Source.MountHole {
    within: {
        min: Point3(-88.4mm, Source.MountHole.exit.Y, 15.7mm)
        max: Point3(-81.8mm, Source.MountHole.entry.Y, 22.4mm)
    }
}
```

Use the tracked [move](../../../fixtures/Regression/InlineStep/production/ftc09-round-move.firmament)
and [removal](../../../fixtures/Regression/InlineStep/production/ftc09-round-remove.firmament)
fixtures for complete runnable sources. A model can combine distinct original hole edits and new drills in source
order. Each cut sees the previous openings, including on shared faces.
Revise the same declaration to change an already edited hole. Single-edit
reports below refer to an individual move or removal. Removal suppresses the void
walls and the two support inner loops; no guessed caps or stock reconstruction
are involved. Surviving topology retains identity. Retired faces have no successor
mapping. Build JSON exposes `importedHoleRemoval` and `inlineStepMigration.removals`
with actual retired walls and preserved counts. Removal creates no hole PMI.
Authored PMI on a removal Model is refused. Source PMI is kept unless it applies
to the removed hole; see [imported annotations](#imported-annotations).

## Historical compatibility

The older HostSize-based Box/shaft replacement prototype remains a compatibility
route, reporting `holeShaft-bounded-rebuild` and `residualSurgery: false`. It does
not provide this imported-body preservation contract. Its historical admission
limitations are recorded in the [audit](../../development/reports/2026-10/HOLE-RECOGNIZE-REPLACE-AUDIT-2026-10-20.md).
Use the pinned `within` form for the qualified production operation.

See the [production closeout](../../development/reports/2026-10/IMPORTED-HOLE-REVISION-PRODUCTION-2026-10-20.md)
for test evidence and the [design contract](../../development/architecture/imported-hole-revisions.md)
for ownership and limits.

See the [recovery-assistance qualification](../../development/reports/2026-10/IMPORTED-FEATURE-ASSISTANCE-2026-10-21.md)
for the cross-boss revision and admission evidence.

## Edge finishes on imported STEP

A pinned `InlineStep` can accept an `EdgeFinish` in `Modify`. Firmament resolves
the named STEP entity in the current solid, proves local clearance, and
exports the edited BRep as STEP. The [single-edge fixture](../../../fixtures/Regression/InlineStep/production/imported-single-edge.firmament)
builds this model from the supplied FreeCAD block.

```firmament
Model ImportedEdge {
    units: mm
    InlineStep Stock {
        path: "../../../../testdata/step242/handcrafted/baseline/block-basic.step"
        textSha256: "c1aa53be306ea90a9b3af53fb807fb532ecd7a22fbbd5ff086a0ee7d9d817f9b"
        geometryOnly: true
    }
    Modify Stock {
        EdgeFinish<Fillet> BreakEdge {
            on: Stock.Edge("#21")
            target: SingleEdge
            radius: 0.1mm
            clearance: 0.02mm
        }
    }
}
```

- `SingleEdge` selects one `EDGE_CURVE` from the pinned file through `Stock.Edge`.
  Eligible selections include straight convex edges between planar faces with
  perpendicular planar end caps, and complete circular outer rims and hole entries.
- `Boundary` selects the whole outer loop of an `ADVANCED_FACE` through `Stock.Face`.
  It accepts a complete circular rim at a planar cap on an exterior cylinder,
  or a convex polygon cap with perpendicular planar sides and straight axial
  corner edges. Polygon loops use mitered corner joins. See the [circular](../../../fixtures/Regression/InlineStep/production/imported-circular-rim.firmament)
  and [polygon](../../../fixtures/Regression/InlineStep/production/imported-polygon-rim.firmament) fixtures.
- `EdgeFinish<Chamfer>` takes equal `distance` on the supports. `EdgeFinish<Fillet>`
  takes `radius`. Optional `clearance` defaults to `0.1mm` and must exceed
  `importTolerance`. Clearance is conservative, so a close configuration can
  require a smaller size even when the intended finish would fit.
- Use a STEP source pin or lock receipt. [Imported annotations](#imported-annotations)
  on the trimmed faces are kept. A finish revision works on a single qualified solid.
  You can apply disjoint finishes in source order while their original STEP
  selectors still resolve.

Reentrant edges, oblique single-edge caps, interrupted circular rims, concave polygon
loops, and intersecting finishes are refused. Select a smaller finish when the
diagnostic reports clearance, or select a supported edge when the endpoint or
support geometry is outside the admitted family. `aetheris analyze stock.step --json`
reports imported STEP entity references. Review those references whenever the
source pin changes.

### Break a circular edge or round a bore entry

Use `aetheris imported-features inspect part.step --json`. Each
`inspection.circularRims` entry gives the center in model coordinates,
cylindrical diameter, whether this is a hole, and the current finish.
A sharp ring has no `kind`. Match its `entity` to
`inspection.circularRimTemplates` for a declaration to put in `Modify part`.
The 0.5 mm example size still needs a clearance check. Give each edit a
unique name. For example, on the STEP exported from the bearing mount,
check the identifiers for the Ø22 bore and Ø44 hub at Z = 28 mm.

```firmament
Modify part {
  EdgeFinish<Chamfer> LeadIn {
    on: part.Edge("#465") target: CircularRim distance: 0.75mm
  }
  EdgeFinish<Fillet> HubLip {
    on: part.Edge("#448") target: CircularRim radius: 1.5mm
  }
}
```

- A circular rim is one full turn between a flat face and a perpendicular
  cylindrical wall. The arcs may be split across matching wall panels.
  The whole circle changes, even when the selector addresses one arc.
  The opposite end of a bore keeps its own finish.
- Use `ReplaceFinish<Fillet> Round { on: part.Edge("#465") radius: 1mm }`
  or `RemoveFinish Sharp { on: part.Edge("#465") }` to revise the added
  finish in the same source. A finish already in the STEP uses
  `part.Face("#…")`. Inspect again after a STEP round trip.
- An equal-leg entry chamfer and a 90° countersink are geometrically
  indistinguishable. Removing the finish leaves the cylindrical bore open.
  Review fastener seating before changing a recess.
- The size plus clearance must fit on the adjacent wall panel and clear
  other trims. Short wall panels, intersecting blends, interrupted circles,
  tapered walls and unequal chamfers can require a different edit. Use
  a pinned single solid and review source PMI before excluding it.

## Edit a pattern on a neutral solid

Run `aetheris imported-features inspect bearing-mount.step --json`. Look under
`inspection.holePatterns` for the measured layout and `inspection.holePatternTemplates`
for a starting edit. Use the reported representative `entity` and pin the file
with `textSha256` set to `inspection.sourceHash`. A template suggests a small
spacing change. Check the dimensions against your design before building it.

For example, the bearing mount has four Ø6.6 mm holes on a 106 × 66 mm grid,
each with an Ø11 mm counterbore 6.5 mm deep. This revision keeps the pattern
center and changes all four seats in one operation. The face numbers in these
examples apply only to this particular export.

```firmament
Modify part {
    EditHolePattern Mounts {
        on: part.Face("#100")
        pitchU: 104mm
        pitchV: 64mm
        diameter: 7mm
        mouthDiameter: 12mm
        counterboreDepth: 6mm
    }
}
```

- `centerU` and `centerV` are absolute coordinates of the pattern center.
  Omit the drilling axis from X, Y, Z to get U and V in order. For example,
  a hole along Y uses X and Z.
- For complete axis-aligned rows and grids, set `columns`, `rows` and the pitch
  between adjacent centers on each repeated axis. Keep 3 to 128 holes.
  For regular bolt circles use `count` (4 to 128), `circleDiameter` and
  `phase` in degrees from +U toward +V. An axis-aligned square counts as a grid.
- The holes must share their support faces, depth and profile. Keep the same
  hole type. Use `blindDepth` for flat bottoms or `includedAngle` for countersinks.
  A missing position or extra off-grid member in the same family prevents grouping.
- The compiler fills the original openings before checking the new layout.
  An invalid destination refuses the whole operation. The default `clearance`
  is 0.1 mm. Tolerances on the holes [go with them](#imported-annotations).

For matching pockets or unbored bosses on one deck, use `sectionPatterns`
and `sectionPatternTemplates`. A pair or a complete grid keeps its member
count. Use `scope: Pattern` on `ResizePocket` or `ResizeBoss` to change shared
dimensions and spacing. Without it only the selected feature changes.
Here the two pockets move from 70 to 72 mm apart and deepen to 7 mm.

```firmament
Modify part {
    ResizePocket Slots {
        on: part.Face("#207")
        scope: Pattern
        pitchX: 72mm
        depth: 7mm
    }
}
```

## Move a face

`OffsetFace` moves one flat face of an imported solid along its normal, and
`MoveFaces` moves several faces together by a vector. Their neighbours are
extended or trimmed to meet them again.

### Resize the part from an end

Use `OffsetFace` to resize a qualified, pinned `InlineStep` solid along one
axis. Select the outside plane that should move. The opposite plane stays
fixed. For example, the top face of Helios's Plate A is `#88`. Its bottom is
at Z = −2 mm, so this places the top at Z = 11.25 mm.

```firmament
Modify part {
  OffsetFace Resize1 {
    on: part.Face("#88")
    size: 13.25mm
    clearance: 1mm
  }
}
```

Supply exactly one of `size` (the finished overall dimension) and `offset`
(the signed change from the current solid). Positive grows the part and
negative shrinks it, even on a negative-axis face. To take 5 mm off the
right side of Plate A, use `on: part.Face("#219") offset: -5mm`.

With `size`, the selected face must be an end of the part: perpendicular to X, Y
or Z, with a parallel opposite face. The kernel looks for a clear section where
only straight walls parallel to the motion need to change length. Through shafts
remain open. Recognized counterbores, countersinks and flat blind floors on the
moving face follow it at constant depth. Other features stay fixed. The kernel
keeps at least 0.1 mm or twice the import tolerance, whichever is larger, across
this section. Use `clearance` to require a larger gap on every rebuild.

### Move any flat face

With `offset`, any flat face can move: a step, the floor or a wall of a pocket, a
rib's side, a sloped or drafted wall, or the large top of a plate with openings
and ribs on it.

```firmament
Modify part {
  OffsetFace Raise {
    on: part.Face("#1399")
    offset: 2mm
  }
}
```

- **Neighbours follow.** Each boundary of the face is found again as the crossing
  of the two surfaces. Walls may be flat, cylindrical, conical, spherical,
  toroidal or freeform, at any angle.
- **Rounds go along.** A round that runs smoothly into the face moves with it at
  its own radius, together with its corners. The next wall stays where it is.
- **Drilled holes** keep the depth of a recognized counterbore, countersink or
  flat blind floor, measured from the face. Other pockets keep their floor in
  place, so they become deeper or shallower.

The part keeps the same faces and edges. A move that would need others is refused,
and the message names the STEP faces:

| Message | What to do |
|---|---|
| `would shrink to nothing` | Use a smaller distance, or remove the small face first |
| `no longer meet in one corner` | A chamfer on the face has to move too. Use `MoveFaces` with both |
| `cannot stay tangent` | The face is one side of a slot or a full round. Move the other faces of that shape too |
| `would push #… through #…`, `carry one boundary … across another` | The face runs into another feature. Use a smaller distance |
| `would leave less than … mm` | Reduce `clearance` or the distance |

### Move several faces as one

`MoveFaces` takes a list of faces and a vector. Use it to slide a rib, a pad or a
pocket, or to move a face with its chamfer.

```firmament
Modify part {
  MoveFaces SlideRib {
    faces: [part.Face("#199"), part.Face("#210"), part.Face("#221"), part.Face("#230"), part.Face("#128")]
    by: [0mm, 6mm, 0mm]
  }
}
```

List every face of the feature that has to move, including flat ends. Rounds that
run smoothly into them are added. Faces that are not listed stay.

Hole edits and face moves run in source order. A hole added before a move uses its
original entry plane. A hole added afterwards uses the new plane. After the move
the whole solid is checked again: every new trim within the import tolerance, no face
through another, and a STEP file that reads back as a qualified solid.
[Imported annotations](#imported-annotations) go with the faces.

## Resize a pocket or a boss

Select the floor of an isolated pocket or the top of a raised boss on a
pinned STEP. The feature recognizer follows the vertical walls to a single
closed loop on the support face. It measures the outline there, including
circular corners. A chamfer around the outside of the stock can stay in place.

For example, use the [machined block](../../../fixtures/Canonical/Learn/03-machined-block.firmament)
as a STEP input. The following changes apply to a file where the pocket
floor is `#119` and the pad top is `#290`. Read the actual IDs from your
file in Helios before editing.

```firmament
Modify part {
  ResizePocket Relief {
    on: part.Face("#119")
    depth: 6mm
    width: 22mm
    length: 17mm
    cornerRadius: 3mm
    centerX: 8mm
    centerY: 1mm
    clearance: 1mm
  }
  ResizeBoss Pad {
    on: part.Face("#290")
    height: 9mm
    width: 16mm
    length: 18mm
    centerX: -18mm
    centerY: -2mm
    clearance: 1mm
  }
}
```

All dimensions are absolute. Omitted values keep the current measurement.
Depth and height start at the supporting surface. Width follows X, length
follows Y, and center coordinates are in the model frame. Use `diameter`
for a round boss. A slot keeps semicircular ends. Only a rounded rectangle
accepts `cornerRadius`. An isolated straight through bore follows its boss,
retaining its diameter and offset from the boss center.

The edit requires a qualified single solid, a +Z feature with vertical
walls, a rectangular deck boundary and a flat rectangular underside.
It checks the wall around bores, remaining floor, perimeter and nearby
features. Clearance defaults to 0.1 mm and must cover twice the import
tolerance. Conservative bounds may reject a close fit. Profile changes
that remove a rail, rotate a slot, join cuts or open a side are unsupported.

A source dimension that the new size contradicts refuses the edit and is named
with both values. See [imported annotations](#imported-annotations).

### Remove a pocket or boss

Use the same original face selectors as for resizing. These examples fill
the pocket in the Machined block and lower its pad flush with the plate.

```firmament
Modify part {
  RemovePocket Restore { on: part.Face("#119") }
  RemoveBoss Flatten { on: part.Face("#290") bores: Keep }
}
```

Use the entity numbers from your own pinned STEP. The kernel resolves each
feature on the solid produced by the preceding edits. For example, moving
a pad and then removing it with `bores: Keep` leaves the bore at the new
location. The through hole runs from the surrounding face to the original
underside at the current diameter. `bores: Fill` closes both openings.
The choice applies to every bore on that boss and is required when bores
are present. Omit `bores` on a solid boss or a pocket.

Removal requires the complete isolated rim of a recognized vertical
feature. A pocket must have an uninterrupted floor. Only straight through
bores are supported on a boss. Remove the boss before adding new holes on
that face. To refer to the rebuilt bore in another hole edit, export and
reimport the revised STEP. The original bore wall selectors expire with
the removed feature. Review and explicitly exclude source PMI as above.

### Change an existing chamfer or fillet

Run `aetheris imported-features inspect part.step --json`. Read
`inspection.finishes` for the measured kind, size in mm, group scope and
representative STEP entity. `inspection.finishTemplates` contains matching
`remove` and `replace` declarations for a body named `part`. Always use
`entity` for the STEP selector. `faces` lists runtime face IDs for picking.

For example, to turn the Machined block’s outer chamfer into a round,
place the following block after the pinned `InlineStep part` declaration.
Substitute the selector returned for your file. Use `inspection.sourceHash`
as `textSha256` if pinning the normalized source text.

```firmament
Modify part {
  ReplaceFinish<Fillet> Round { on: part.Face("#581") radius: 2mm }
}
```

To change the same group again in the same revision, keep that selector.
For a bevel use `ReplaceFinish<Chamfer> Break { on: part.Face("#581") distance: 1.5mm }`.
To restore the intersection of the support planes use
`RemoveFinish Square { on: part.Face("#581") }`. Removal retires the selector.
After exporting and reopening a STEP file, inspect it again for new selectors.

- A single straight convex edge needs perpendicular planar supports and flat
  ends. A uniform convex polygon rim changes as a group, including its
  mitres. Pick the finish strip, not the adjoining top face. Recognition
  describes the geometry and cannot establish the original author's intent.
- Fillets have constant radius. Chamfers have equal legs. Optional `clearance`
  on replacement defaults to 0.1 mm. Both dimensions must exceed the import
  tolerance. The compiler rechecks the restored sharp edge and replacement
  against nearby boundaries. Reduce the requested size if it reaches a hole.
- A rounded pocket profile uses `ResizePocket` and `cornerRadius`. Partial
  chains, unequal setbacks, variable blends, freeform
  corners and interrupted rails are outside this edit. Inspection is a
  proposal. Only a successful build verifies the result and its STEP reimport.
- A source requirement on the finish itself, such as its radius, refuses the
  change. [Release it](#imported-annotations) to continue.
