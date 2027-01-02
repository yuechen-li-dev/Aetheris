# CTC-02 rebuilt from its landmarks

The first round stopped at 65.9 % of the casting's surface with five gaps. They are closed. `fixtures/Regression/Decompile/ctc-02.firmament`
now covers 99.9 % within 0.02 mm, and 0.1 % of it is not in the original.

| | Original | Rebuild |
| --- | --- | --- |
| Volume (OpenCascade, the closed shell) | 47,106,787.8 mm3 | 47,106,941.8 mm3 |
| Centre of mass | -0.0040, 358.6209, -178.1696 | -0.0041, 358.6203, -178.1703 |
| Faces | 635 | 565 |

OpenCascade reads the rebuild as one valid, closed solid. So it does for walls of 32 and 48 mm, 1 and 3 degrees of draft, a 20 mm
inside radius, a longer body, a deeper body, a 5 degree foot and a larger pad foot. Corner rounds of 35 and 55 mm are refused, and
rightly: the first reaches an ear, and the second uses up a wall.

## The five gaps

1. **Ears.** One outline for each size, mirrored. A Template was not needed. They are ordinary Adds that start on a leaning plane. The
   undercut rule was wrong for them: where the support leans the other way, the lug's underside faces the way the tool leaves.
2. **Pads on leaning walls.** `Boss { from: <plane at the flat end>; to: Shell }`. A side with constant draft has one normal along each of its rulings,
   so the rolling ball's centre on a ruling is the root of one linear equation. That covers circles, ellipses and rounded outlines at any lean.
3. **Corners that turn in and out.** The same equation, for a run of edges along a flat face. Upright corners go first, then each rim is one run. Runs
   can end on other flat faces at an angle, which the ear roots need.
4. **Holes from below** already had a route, which was too careful beside slanted walls.
5. **The seal groove** is `Groove<Rectangular>` along its middle line. It now works on a Compose face, and divides the face in two.

`Hole<Stepped>` and `Hole<Spotface>` were missing as well. The spotfaces run out over the round of a leaning underside.

## Hollow

`Compose<Hollow>` now gives the cavity its rounds from the outside ones: R - t where the wall turns out, R + t where it turns in. `inside` states
another radius. This casting needs it, since it has R25 on both sides of a 40 mm wall, which is not a constant wall at the corners.
`hollow: false` keeps lugs, feet and openings out of the hollowing.

## Found on the way

- A loop that no face owns, left by a drill point, stopped the merging of split walls. Yesterday's refusal of a thinner wall came from that.
- Clearance proofs took a trimmed cylinder or ball corner for the whole one. A cylinder's extent is that of its boundary, since each
  of its points is on a ruling between two boundary points.
- Two mirrored planes, measured 0.0003 mm apart, made a storey of that height.

## Landmarks

Every pad and side hole had to be given a plane by hand, and its sites converted to that plane's axes. The file now has both. A
fill inside an opening is reported as a groove with its width, depth and middle line. Bores are told from their square side, with `steps` to paste.

## Not the same

The foot's recess has six corners where the original's walls taper to R6.8 above an R8 floor round. That ball does not fit, and the original has a free-form
patch there. The rebuild has a plain R8 and is up to 0.52 mm away.

## Open

- Aetheris's own reader turns rational surfaces into plain splines and says how far they moved. Its copy of these corner rounds is up to 0.087 mm
  off. The file is not: OpenCascade finds edges and surfaces within 0.0002 mm.
- Runs pass planes, cylinders and cones, not freeform faces.
- There is still no comparison with an LLM that gets only the STEP file and its drawing.
