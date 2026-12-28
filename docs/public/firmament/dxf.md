# DXF drawings

A DXF can enter a design in two ways:

| You have | Use |
|---|---|
| An outline to cut or extrude | [`Profile Outline = Dxf { … }`](#an-outline-in-the-source) in your source |
| A dimensioned plan view of a flat part | [`aetheris dxf`](#a-dimensioned-drawing-as-a-part), which writes the whole part |

Only text (ASCII) DXF files are read, from release 12 on. Save a binary DXF or a DWG as text DXF first.

## An outline in the source

```firmament
Model Plate {
    units: mm
    Profile Outline = Dxf {
        file: "plate.dxf"
        layer: "CUT"
        origin: [100mm, 50mm]
    }
    Extrude Body { profile: Outline; from: 0mm; to: 14mm }
}
```

The outer loop is the boundary, and the loops and circles inside it are openings. The result is an ordinary Profile:
a `Compose` can use it as its Base, holes can be added to it, and its edges can carry tolerances.

| Field | Meaning |
|---|---|
| `file` | The name of a DXF in the same folder as the source |
| `layer` | Read this layer only. Without it, every visible layer is read |
| `units` | `mm` or `inch`, for a file that does not state its unit. A file that does must not be given another one |
| `origin` | The point of the drawing that becomes `[0mm, 0mm]`, at true size. Without it, the drawing's own zero is used |
| `sha256` | Optional. The part is refused when the drawing changes. Line ends do not count. When it differs, the error gives the new value |

The file is read again at every build. Dimensions in it are not used here; the outline has the size that is drawn.
An arc that rounds two straight edges becomes a `Round` on their corner.

**Names.** Straight edges on the outside of the part are `Left`, `Right`, `Bottom` and `Top`. The others are
`Side1`, `Side2` and so on, arcs are `Arc3`, and a rounded corner is named after the edge before it, such as
`LeftRound`. Openings are the loops `Window1`, `Window2` and, for circles, `Hole1`, `Hole2`. They count in the order
in which the file's objects were made, so a new object does not rename the old ones.

```firmament
Distance Width { between: [face(Body.Side("profile:Outline.Outer.Left")), face(Body.Side("profile:Outline.Outer.Right"))] value: 160mm tolerance: 0.2mm }
Dimension Slot { target: [Outline.Window1Arc1.Radius, Outline.Window1Arc3.Radius] tolerance: 0.1mm }
```

**What is refused.** Everything on the layers that are read must be understood. A gap, a branch, two separate outlines,
a shape inside an opening, a spline, an ellipse, a block or a dashed line stops the build, with the place in the
drawing. Name the layer if the file holds more than the part. Notes, dimensions, centre lines, hidden objects and
paper space are passed over.

See [`dxf-profile.firmament`](../../../fixtures/Canonical/Profiles/dxf-profile.firmament).

## A dimensioned drawing as a part

```bash
aetheris dxf plate.dxf --thickness 14mm --tolerance m --back A
```

This writes `plate.firmament`: a Template whose parameters are the drawing's dimensions, with its tolerances as
requirements on the finished faces. After that, the source is the design and the drawing is no longer read.

| Option | Meaning |
|---|---|
| `--thickness 14mm` | Required, as a plan view does not show it. `0.5in` also works |
| `--tolerance f\|m\|c\|v` | ISO 2768-1 class for sizes without a tolerance of their own |
| `--back A` | The datum letter of the back face, which a plan view cannot show |
| `--layer CUT` | Read this layer only. The dimensions must be on it too |
| `--units mm\|inch` | For a file that does not state its unit |
| `--name`, `--out`, `--force`, `--json` | Name of the part, output file, replace that file, machine-readable result |

In the Helios editor, choose the `.dxf` with **Open file**. A dialog asks for the thickness, for the unit if the file does not state it,
and whether to make a dimensioned part or use the outline.

### How a drawing is read

- **Dimensions are parameters.** Starting at the lower left corner, each horizontal or vertical dimension places the
  next edge or centre, so a position reads like `width - side4ToRight`. There is no constraint solver.
- **Sizes and tolerances** become `Distance`, `Location`, `HoleDiameter` and `Dimension` records. `4X` applies to four
  features, and only if four of that size are drawn.
- **Tolerance frames** apply to the edge or hole that their leader touches. A frame with one letter is a datum.
- **Brackets** mark a [reference](pmi.md) and a box marks a basic size.

Typed text that differs from the drawn size is refused, because nobody can tell from the file which one is right.
So are `DEEP`, `CBORE` and `CSK`, because only through holes are read.

The command lists what the drawing leaves open: edges and holes that no dimension places, dimensions that repeat
others, and slanted, angular and ordinate dimensions, which are not used. The same list stands at the top of the file.
