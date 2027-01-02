# Generate dimensioned engineering drawings

A drawing must define the nominal part without requiring its CAD file or measuring
its picture. The compiler distinguishes nominal geometry coverage, specified
limits, material and actual process qualification. Searchable PDF text and a clean
layout are presentation checks, not manufacturing approval.

Helios exposes PDF, SVG, DXF and PPTX in **Export** for supported parts, using this same
dimension planner. Selecting several formats downloads a ZIP. The browser projects
the current compiled STEP and checks that authored PMI has not disappeared; it does
not invent material, tolerances or signoffs. Use the authoring workflow below to
supply those requirements. Assembly/Scene automatic drawings are not exposed there.

## Generate a dimensioned plate

```powershell
aetheris drawing generate fixtures/Regression/DrawingGeneration/inspection-plate.firmament --out-dir artifacts/local/drawing/inspection-plate --linear-tolerance 0.1 --angular-tolerance 0.5 --material "6061-T6 aluminium" --drawn-by "Codex (AI)" --date 2026-10-18 --json
```

`generate` also accepts `.step` / `.stp`. The default output directory is
`artifacts/local/drawing/<source-name>`. PDF, SVG, DXF, editable PPTX, Drawing IR and a
validation report share the same dimension plan. A Markdown file beside them holds the
same notes and tables as text, for a program or an AI agent to read. The compiler preserves source and
body geometry. Generation options are explicit drawing authoring inputs; they do
not rewrite the part or add these requirements to its AP242 PMI.

To design the drawing yourself, with tolerances, inspection methods and notes, write a
[part drawing](firmament/part-drawing.md).

## Which sheets you get

`generate` takes the first of these that the part allows:

1. **Complete sheets** (A4, or A3 for a bored boss), when the
   [planner](#what-gets-dimensioned-automatically) can prove that the dimensions
   define the whole part.
2. **[Model sheets](#sheets-from-any-step-model)** (A3), dimensioned from the faces
   and holes of any single solid. Anything the file does not state is listed as open.
3. **[Reference views](#explicit-reference-visualization)**, when the solid cannot be
   measured.

Add `--complete-only` to stop unless the first is possible. Conflicting requirements
always stop generation.

## Sheets from any STEP model

```powershell
aetheris drawing generate testdata/step242/nist/nist_ctc_01_asme1_ap242-e1.stp --out-dir artifacts/local/drawing/ctc01
```

This works on a supplier's file with no Firmament source. Every size is in
millimetres and read from the exact surfaces, whatever unit the file uses.

- **Overview.** Top, front, right and isometric views. The levels of the flat faces
  are written on rulers outside each view. No extension line crosses the part.
- **Holes.** Each hole has a tag such as `H3.2`: type H3, second of its kind. Each
  type is drawn once in section with its steps, depths and limits, and every hole has
  a row with X, Y and Z. Holes in other directions get a view along their axis.
- **Sections.** Cuts through the largest holes and pockets, with the cut material
  hatched and the plane marked in the view it crosses.
- **Tables.** Slots, bosses, rounds, flat faces, and every datum, tolerance, finish
  and weld the file states, with the feature each applies to named in words.

Every fact can be read from one table row. You never need to follow a line to find
out what a number belongs to. All positions start from one zero, printed in the notes:
the planar datums in letter order, or the lowest face where there is none.

The notes give the share of faces the dimensions locate, such as `LOCATE 128 OF 140
FACES`. Freeform faces are not dimensioned. The title block reads `TOLERANCE OR MATERIAL
OPEN` until you supply `--linear-tolerance`, `--angular-tolerance` and `--material`
or the file states them. A dense part can take a minute.

## Assign requirements to views

Put a named `Bundle` in the part’s existing `Pmi` block. For the inspection plate above,
these two declarations group four of the hole size requirements.

```firmament
Bundle Locating {
  records: [Size1, Size2]
  view: Top
}
Bundle Fasteners {
  records: [Size3, Size4]
  view: Top
}
```

The two groups get separate Top registers. Each register contains at most
five requirements. Match each balloon to a table ID on that sheet. Several
registers can share one projection. A note without
a geometric target belongs in the table alone. A hole callout includes its
counterbore or countersink details when the AP242 projection supplies them.

Choose `Top`, `Front` or `Right`. Omit `view` to let each feature choose its
projection. That can split a group across views. A record belongs to at most
one bundle. Use unique record names. An individual `Label` must agree with
the group's explicit view. Keep the Firmament source to preserve the grouping.
A standalone STEP carries the requirements without these presentation choices.

Dimensioned parts retain their defining dimensions, coordinates and notes on
the main sheets. Bundle sheets supplement them. On reference drawings the
remaining PMI stays in the automatic schedule. Grouping never supplies missing
limits or upgrades a reference drawing to a manufacturing definition.
PDF, SVG and PPTX share the same sheet plan and measured column widths.
When space permits, a dimensioned sheet includes an isometric orientation view.

### Dimension a plate with a bored boss

Generate the [bearing mount](../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)
from Firmament or its exported AP242 file. The part supplies the linear limits,
the datum frame and the geometric controls.

```powershell
aetheris drawing generate fixtures/Canonical/PMI/showcase-bearing-mount.firmament --out-dir artifacts/local/drawing/mount --json
```

Print the two A3 sheets at actual size. On sheet 1 the top and front views
give the stock size, boss rise and datum faces. Read the hub and pocket
centers from the finished edges. A hatched cut across the pocket gives the
depth below the deck. On sheet 2 the H labels identify individual axes in
the basic coordinate table. Apply the position control for each group.
Read both mounting diameters and the seat depth on the enlarged axial cut.
Follow the radial arrows on the plan view. The outer hub, the through
bore and a representative counterbore each have their own arrow. If the
pattern changes, the seat arrow follows an actual hole in the revised part.

The source specifies a 45 degree break without an angular tolerance. The
default sheets mark that angle nominal and flag the missing requirement.
For a review with a proposed half-degree allowance, add
`--angular-tolerance 0.5`. This drawing input applies only to the perimeter
break. A plate-wide `--linear-tolerance` would conflict with the selected
size and location requirements and is rejected. Check the relationship
between each seat and its shaft before release. The position control is on
the shaft and the example gives no separate seat alignment limit.

The planner recognizes a rectangular plate with a full upper 45 degree
chamfer, one round boss with a coaxial through bore, identical rounded
rectangular pockets and one matching group of top counterbores. It needs
the size, depth, location, datum and control associations shown in the
example. It matches the faces of the finished solid, checks coverage and
compares the dimensioned volume with the exact boundary integral. Missing
numeric limits keep the sheets in review. With limits present, the compiler
screens conservative clearance envelopes for floors, walls and neighboring
features. It assumes ideal datum planes, straight axes and concentric seats.
A review still needs engineering approval and process capability evidence.

### Compact reference sheets

The [bearing mount](../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)
with `--reference-only` uses eight independent bundles and prints on two A3 landscape sheets.
Sheet 1 places the form, pocket and elevation registers next to aligned
orthographic views and an isometric. General notes sit beside the title block.
Sheet 2 enlarges the top view and keeps the axis register with the position
controls. Read the scale at each view. Print at actual size to keep that scale.

The compiler tries this layout for reference drawings with at least four
bundled registers, a single resolved top-view basic location table and no
manual label placements. It packs whole registers, preserves their view
directions, then checks the projected leaders and labels together. If a
requirement or placement does not fit, the separate A4 sheets remain available
automatically. Unbundled geometry requirements and incomplete axis frames
also retain the separate sheets.

### Basic locations for a position control

On reference drawings, **Basic axis locations** keys each physical axis to
its position control by table ID. Read X to the right and Y up in the top
view. Both distances are signed from the named datum planes. A datum on the
right can therefore give negative X values. The nominal diameter identifies
the feature. The size limits and position tolerance stay in the PMI tables.

The compiler reads the final cylinder axes and datum planes through their
AP242 associations. It needs Z-parallel axes and three simple planar datums,
primary normal to Z and the other two normal to X and Y in either order.
Split walls on the same axis and diameter give one row. An unresolved frame,
mixed wall diameters on one axis or a quantity mismatch leaves that control
out of the coordinate table and adds a warning to the overview.

Try the [bearing mount](../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament)
with `drawing generate` and `--reference-only`. Moving a hole changes its
coordinates without editing the drawing. Separate `Location` records locate
both pockets and the hub. These ordinary dimensions carry no position control.

## What gets dimensioned automatically

- Rectangular plate or box stock with holes normal to its top or bottom.
- [Plates with a bored boss](#dimension-a-plate-with-a-bored-boss) in the supported semantic PMI family.
- A square-cornered L section in XZ, extruded along Y, with the upright at
  minimum X and the foot at minimum Z. The front shows the two wall thicknesses
  and both leg lengths. The top gives the width. T holes are on the foot and
  R holes on the upright. Read U to the right and V upwards from the lower
  left of the named view. For example, R1 at 13, 38 is 13 mm from the left
  edge of the right view and 38 mm above the bottom of the bracket.

The compiler traces circular trims through the final solid to distinguish
through holes, flat or drill-point blind holes, and through holes with a
counterbore or countersink. The schedule groups only matching sections and
limits. A drill depth ends at full diameter. A counterbore gives diameter
and depth. A countersink gives major diameter and included angle. The named
face identifies the open end. Dashed lines show those sections in elevation.

Try the [adapter](../../fixtures/Regression/DrawingGeneration/counterbored-adapter.firmament)
or [bracket](../../fixtures/Regression/DrawingGeneration/drilled-angle.firmament)
in the command above. Omit the material and tolerance flags to see the
nominal-only result. Section tolerances and interference at the limits remain
unqualified for detailed holes and drilled angles.

Recognition requires a single closed solid, straight stock edges, separated
openings and supported analytical walls. Outside the bored boss family, fillets, chamfers, pockets, bosses,
oblique holes, partial breakouts and unsupported PMI need authored dimensions.
The CLI and Helios draw such a part as [model sheets](#sheets-from-any-step-model),
and `--complete-only` rejects it. Conflicting PMI, illegible
layouts and missing export labels stop generation.

For automatic drawings the compiler reads back the status from all three
outputs. On dimensioned sheets it also compares the printed dimensions,
identifiers, schedule cells and notes, including repeated values. The
validation JSON records the number of labels checked per format and file
hashes. A text check cannot establish fit or process capability.

The [code-native bracket rehearsal](code-native-bracket.md) demonstrates the
authored route for a traced L outline with a countersunk through hole. Its final
PDF is independently reconstructed and compared with STEP for two parameter sets.
That bounded authoring helper does not extend the automatic recognition family.

A qualified plate receives:

- Exact controlling width and height dimensions, and thickness on an aligned edge
  view. These values come from stock planes, not sampled display bounds.
- Hole center marks and IDs, a coordinate schedule from the left and bottom
  finished edges, entry-face/orientation information, and through or blind extent.
  Visible X0 and Y0 leaders identify those zero edges; `(0,0)` marks their
  intersection on the top face. The table's X and Y headers each state their
  bilateral tolerance, for example `X ±0.1` and `Y ±0.1` (mm).
- Grouped diameter/limit callouts only when size, limits and extent agree.
  Original PMI names, targets and face identities remain in provenance.
- A datum indication on the actual associated plane in a useful view. Coordinate
  edge references do not silently create extra GD&T datums.
- Dashed hole outlines in the front view. Cylinder seams are omitted.

Coordinates are independent baseline dimensions. No row/column pattern is guessed
from an apparently regular picture. Irregular coordinates remain individual values.
Hole schedules paginate beyond twelve rows; more than four distinct size/limit
groups currently requires authored sheet allocation. Crowded labels or oversized
values reject instead of clipping, shrinking or omitting engineering information.

## Tolerances and manufacturing authority

`--linear-tolerance <mm>` explicitly specifies bilateral stock-size and X/Y
coordinate limits. `--angular-tolerance <degrees>` specifies the general angular
allowance. `--material <name>` supplies the material for the drawing. These are
not defaults and never override existing diameter PMI.

Each table coordinate is measured from its marked zero edge with its own ± limit;
the two limits define independent Cartesian intervals, not a circular GD&T position
zone. X0/Y0 are drawing coordinate references, distinct from authored datum PMI
such as A. They do not silently add B/C datum requirements to the source or AP242.
An unspecified coordinate tolerance prints `NOM` in each header and remains an
incomplete requirement.

Without these inputs, nominal dimensions are still complete for a recognized part,
but the sheet prominently identifies missing requirements and is not for
manufacture. Missing hole diameter tolerances remain missing as well. JSON reports
`nominalGeometryComplete`, `dimensionalTolerancesComplete`, `materialSpecified`,
`processCapabilityVerified` and `missingRequirements` independently. Authored
Drawing compilation has no automatic coverage assessment; its evidence remains
unassessed rather than implicitly complete.

The planner checks positive stock/diameter intervals and screens remaining hole
webs against Cartesian entry-center limits and cylinder-axis lean on ideal
orthogonal stock. The evidence records that assumption. This bounded interference
screen does not qualify stock form, general angular stacks, surface finish,
inspection uncertainty, a manufacturing process or functional fit. It is not
permission to declare a part manufacture-ready.

For the example, the retained source diameter limits are 3.98-4.05 mm. Those are
source requirements, not a claim that ordinary drilling will meet them, nor an M4
clearance-fit designation. A suitable finishing/inspection process must be agreed.
See the material/process-dependent [Protolabs machining capability table](https://www.protolabs.com/services/cnc-machining/precision-machining-tolerances/).

Conflicting diameter, depth or quantity PMI rejects. Unknown dimension kinds,
unlocated PMI and unqualified AP242 families also reject; semantic requirements
cannot disappear because nominal geometry looks plausible. Automatic PMI readback
currently admits the existing Aetheris millimetre subset, not universal third-party
AP242 PMI. Use multiline fields inside source PMI declarations; some semicolon
forms remain frontend debt.

## Explicit reference visualization

```powershell
aetheris drawing generate model.step --reference-only --out-dir artifacts/local/drawing/reference --json
```

This draws the PMI a file already carries on wireframe views. Sheets are marked
**REFERENCE ONLY / NOT FOR MANUFACTURE**, and nominal completeness is false.
Manufacturing generation options are rejected in this mode. Unsupported wireframe
geometry also reports a named error. A reference view is not a substitute for
complete dimensions. The part's sampled envelope is stated in the sheet notes.

The first sheet is an overview: TOP above FRONT and RIGHT beside FRONT, aligned in
third-angle projection at one standard scale (1:1, 1:2, 1:5, 1:10, ...) chosen as
the largest that fits the part above the title block. Hidden edges are thin, grey
and dashed; a view whose hidden edges would outweigh its visible ones shows visible
edges only. The isometric shows visible edges and the outlines of curved faces
only, at its own standard scale, in the top-right space or, when that is larger,
the full-height space right of RIGHT. Every view is labelled with its name and
scale as a ratio, such as `SCALE 1:10`.

Each requirement is a numbered balloon on the view that shows its faces best, and
one row of the **PMI SCHEDULE** sheets that follow: ID, characteristic,
requirement, datum reference frame and the STEP entity it came from. Datum features
keep their letter in a box. Reading requirements from a table rather than from
leaders that cross the part is deliberate, and it keeps every control's datums in
one column.

Balloons sit on rings around the view, never on the geometry. Each takes the free
place nearest the direction of its feature from the view's centre, so leaders stay
short and in order; a place whose leader would cross another leader or many model
edges costs more, and crossing pairs are swapped when that removes the crossing. A
leader to an edge or hole ends in an arrowhead; a leader to a surface seen face-on
ends in a dot inside that surface; a datum feature's leader ends in a filled
triangle. Each view sheet holds up to 18 balloons; more continue on another sheet
of the same view. A balloon with no free place rejects with
`drawing-layout-impossible`, naming the balloon, its anchor and the view.

AP242 files from other producers are read through the schema, so their PMI is
written in millimetres (angles in degrees) whatever unit the file uses: a
`0.005 in` flatness per `0.25 in` square reads `0.127 /6.35×6.35`. Projected
zones (`P 10.795`), unequally disposed profiles (`U 0.5`), per-unit controls
(`/15`, `/Ø25.4`), common datums (`A-B`), MAX/MIN/AVG value qualifiers and
symmetry and concentricity controls are written as such. Sizes use Ø, R, SØ and SR.
A size or location the file states without a value is listed with the model's
nominal in parentheses and `NO VALUE IN FILE`; the drawing does not present it as a
requirement.

Records attached to auxiliary geometry instead of faces (datum target points,
isolated centre lines) are ballooned at that geometry. A record with no location
on the part (no face, and no auxiliary geometry inside the part's envelope) is
listed in the schedule as `NOT LOCATED` and gets no balloon; it is never dropped.

### Placing balloons by hand

A `Label` in the model's `Pmi` block moves one balloon. It changes where the
balloon is drawn, never the requirement. From
[`fixtures/Canonical/PMI/nist-ctc01-drawing-labels.firmament`](../../fixtures/Canonical/PMI/nist-ctc01-drawing-labels.firmament):

```firmament
Pmi {
    Label TopFlatness {
        record: "#57"
        side: Above
    }
    Label DatumA {
        record: A
        at: [120mm, 34mm]
    }
    Label SlotLocation {
        record: "#24"
        view: Front
        side: Below
    }
}
```

- `record` names the PMI record: `"#N"` is entity N of an imported STEP file (the
  STEP column of the schedule), any other value is a record name, such as a datum
  letter or a record declared in this `Pmi` block.
- `view` is `Top`, `Front` or `Right`: the view sheet that shows the balloon.
- `side` is `Left`, `Right`, `Above` or `Below` its view; the balloon takes the
  best free place on that side.
- `at` is the balloon's centre in millimetres from the sheet's top-left corner;
  it is used as written.

A Label sets at least one of `view`, `side` and `at`. An unknown field, an invalid
value or a record the part does not have rejects with
`firmament-v2-pmi-label-invalid` and the reason; a record that does not survive
export rejects drawing generation with `drawing-label-record-unresolved`.

The same PMI becomes a 3D model with callouts:

```powershell
aetheris mesh nist_ctc_01_asme1_ap242-e1.stp --format glb --output artifacts/local/mesh/ctc01.glb --json
```

The GLB holds the part in millimetres and one semantic record per requirement, regenerated
from the semantic records: feature control frames, datum symbols, sizes with their
limits, angles in degrees, and the parameters above. The file's own presentation
glyphs are not reused. A requirement on several faces, or on a cone, torus or
freeform face, points at its largest face; a hole whose axis is not Z points at its
wall. A size on several alike holes that states no quantity is drawn as one `2X`
callout on all of them; one size on holes of different diameters rejects with
`pmi-display-target-multiple-unsupported`. Records with no face on the part are listed in the notes panel as
`NOT LOCATED ON PART`. On a crowded part a callout slides sideways along its face
before reaching further out; one with no free place rejects with
`pmi-display-layout-no-space`.

In plan, read the baseline dimensions from the datum edges. A boxed
coordinate is basic. A repeated value such as `3X 45 ±0.2` covers three
distinct centers at that distance from the same edge. They share a label
only when the limits and visibility group agree. Each center retains its
own mark, face references and inspection identity. The layout checks the
plan and two front oblique views. Rotate toward the annotation plane or
isolate a bundle if another angle puts text edge-on or behind other ink.

## Authored drawings and formats

`aetheris drawing compile <drawing.firmament> --out-dir <directory>` retains explicit
Drawing/Templates, selected views, metadata Records, design tables, Assembly BOMs
and reviews. `generate` delegates a source's explicit Drawing declaration to that
owner. Automatic generation options cannot silently alter an authored drawing.

Within an authored View, `HiddenLines: Wireframe` uses the shared trimmed BRep
wireframe sampler. `VisibleOnly` and `VisibleAndHidden` retain existing bounded
occlusion behavior. Wireframe can show rear geometry but cannot replace dimensions
or supply an unstated hole depth.

PDF uses embedded Inter, searchable text and vector strokes. SVG, React and editable
PPTX consume the same annotation geometry and table data. PPTX requires Inter in the
editor for matching metrics. Text/leader/model and table keepouts are checked;
layout errors reject. Automatic Assembly planning remains separate work.

The DXF is ASCII R12. Sheets sit one below another in paper millimetres, so measure a
view at the scale printed on it. Visible edges, hidden edges, hatching, dimensions,
PMI and tables are on their own layers. Lines and text are plain entities, not
associative dimensions. For a flat pattern at true size use [Sheet Metal](firmament/sheet-metal.md). No general ISO/ASME certification is claimed.

## Title table and traceability

Every sheet has a merged-cell title table for title/identity, material, part number,
revision, scale, units, sheet and status. Separate Drawn / Checked / Approved names
and dates are explicit paired inputs:

- `--drawn-by <name> --date <yyyy-MM-dd>`
- `--checked-by <name> --checked-date <yyyy-MM-dd>`
- `--approved-by <name> --approved-date <yyyy-MM-dd>`

These flags also work with `drawing compile`. The authored metadata Record can
supply `DrawnBy`/`DrawnDate`, `CheckedBy`/`CheckedDate` and
`ApprovedBy`/`ApprovedDate`; legacy `Author`/`Date` remain the Drawn fallback.
Unperformed reviews remain blank. Preparation credit, including AI assistance,
is traceability rather than a digital signature or automatic engineering approval.

## Reconstruction qualification

The regression reader `fixtures/Regression/DrawingGeneration/reconstruct_from_pdf.py`
reads only visible PDF dimensions and tables, writes a fresh Firmament source and
can compile it through the real CLI. It does not read the original source, Drawing
IR or embedded attachments. Compare that frozen reconstruction with the original
only afterward. The witness is bounded to this plate convention, not general OCR
or an automatic engineering reviewer.

The layout follows the completeness and nonredundancy principles in
[MIT's engineering drawing guide](https://ocw.mit.edu/courses/2-007-design-and-manufacturing-i-spring-2009/pages/related-resources/drawing_and_sketching/).
