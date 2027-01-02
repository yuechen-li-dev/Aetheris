# Part drawings that can be inspected

A `PartDrawing` is a drawing you design for a part: which views, which requirements, and how each requirement is measured.
Aetheris reads every size off the part's own geometry and stops if a tolerance cannot be measured the way you say.

```bash
aetheris drawing generate housing.drawing.firmament --out-dir artifacts/local/drawing/housing
```

You get an A3 drawing as PDF, SVG, DXF and editable PowerPoint. Sheet 1 is the drawing. Sheet 2 is the inspection plan.
`<name>.inspection.csv` is the same plan for a spreadsheet, with columns for readings. The
[power header](../../../fixtures/Canonical/PowerHeader/housing.drawing.firmament) has three complete examples.

## A requirement

```firmament
PartDrawing HousingDrawing {
  part: "housing.firmament"; title: "Power header housing, 2 x 5"; number: "PH10-01"; revision: "A";
  material: "PA66 GF30, BLACK"; company: "Aetheris"; drawnBy: "Claude"; date: 2027-01-02;

  View Top { from: Top; scale: 5; at: [94mm, 72mm] }

  Bundle PlugFit { records: [OpeningWidth]; purpose: "THE PLUG GOES IN WITHOUT FORCE." }
  Dimension OpeningWidth {
    number: 1; critical: true;
    view: Top; along: Y; from: [-1.5mm, -3.365mm, 8mm]; to: [-1.5mm, 3.365mm, 8mm]; side: Left;
    value: 6.73mm; tolerance: 0.1mm;
    method: Caliper; stage: Sample; where: "Inside jaws 2 mm below the rim, at mid-length";
  }
}
```

- **The name is the identity.** If the part's [`Pmi`](pmi.md) has a record of that name, leave out `value` and the limits:
  they come from there. Every toleranced `Distance`, `Dimension` and diameter in the part's `Pmi` has to be on the drawing.
- `number` is an optional alias for customers who say "Dim. 1". It is drawn in a circle.
- `critical: true` draws the customer's mark instead: `criticalMark: Triangle`, `Diamond` or `Square`.
- `from` and `to` are where the tool touches, in the part's millimetres, and `along` is the direction measured. Each point
  must be on the surface, and `value` must be what the part measures there.
- Limits are `tolerance:` for both sides, or `plus:` and `minus:`.
- Every requirement belongs to one `Bundle`, whose `purpose` says what it is for.
- `side: Above`, `Below`, `Left` or `Right` stacks a dimension line beside the view. `label: [right, down]` puts the text at
  the end of a leader instead.

Other entries:

| Entry | What it is |
| --- | --- |
| `Position` | A position tolerance: `at`, `zone`, `datums`, `count`. Each datum needs a `Datum` on the drawing |
| `Check` | A requirement in words, such as a go gage or a force |
| `Reference` | A size for information, in parentheses. `basic: true` boxes it. `advice: true` gives limits for somebody else's part |
| `View` | `from` a side, or a section with `cut`, `through` and `letter`. `part:` shows another part, such as the board |
| `Callout`, `Note`, `Item` | A leader with text, a general note, a row of an assembly's parts list |

## What is checked

`method` is one of the tools below. `stage` is `FirstArticle`, `Sample` or `Every`.

| Method | Smallest total tolerance | Has to be true |
| --- | --- | --- |
| `Ruler` | 1 mm | Both ends open from one side |
| `Caliper` | 0.2 mm | Both jaws get in from one side; a gap is 3 mm or wider |
| `Micrometer` | 0.04 mm | The outside of something |
| `DepthGage` | 0.2 mm | A step, with the lower face open above |
| `HeightGage` | 0.1 mm | One end stands on the plate, the other is open above |
| `PinGage` | 0.03 mm | A round hole, open at one end. Pass or fail only |
| `AOI` | 0.05 mm | The camera sees it in the view it is drawn in. One requirement per line |
| `Optical` | 0.03 mm | The camera sees it in that view |
| `CMM` | 0.03 mm | |
| `GoGage`, `Visual` | | Pass or fail only |
| `ForceGage` | | |

The tolerances are usual shop values: about ten times what the tool resolves in practice. Give your shop's own with
`Gage Caliper { finest: 0.1mm }`, and a second camera with `Gage AOI { stations: 2 }`.

The drawing stops, naming the requirement, when:

- it has no method, no stage or no purpose;
- the tool cannot reach it, or cannot judge a tolerance that small;
- it is critical and its method only says pass or fail, because a capability study needs values;
- it asks for a hand tool on every part;
- the line has fewer cameras than the drawing asks for;
- the part no longer measures what the drawing says;
- text runs into other text, a line, the part or a table.

## What it does not prove

- The reach check looks along straight lines. It does not know the size of a real jaw or a gage's stem.
- It does not know whether your process can hold a tolerance.
- It does not add up tolerance chains. Say what you worked out in the bundle's purpose or beside the part.
- Points are plain coordinates. When the part changes size, the drawing stops and you move them.
- It follows common practice for third-angle views and position symbols. No ISO or ASME certification is claimed.
