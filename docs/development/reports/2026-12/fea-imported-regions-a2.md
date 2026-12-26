# Named regions on imported STEP parts (A2)

An imported part has no feature names, only STEP entity numbers, and those change with every export. An analysis that said
`Source.face(#170)` could silently hold another face after a revision.

## What changed

- `Recognize` takes `Planar`, `Cylindrical` and `FaceSet` regions beside the hole kinds. Conditions name them: `region: Source.Base`.
- **Evidence is measured on every import.** `radius`, `area`, `normal` and `center` are compared with the built faces. Before,
  a region that claimed a radius of 999 mm on a flat face was accepted without a word.
- A mismatch is an error. It gives the measured values and, when exactly one other face fits the evidence, its new number.
- A face with a twin needs its `center`. The error contains the line to paste.
- `aetheris fea regions part.step` lists every face with a ready `Region` line.
- A raw `Source.face(#170)` still works, with the warning `fea-region-unnamed`.
- `Bearing` works on any cylindrical wall, also of an imported part. The pressure follows a cosine and is scaled so that its
  resultant is exactly the stated load.

Tolerances: area 0.1 %, radius 0.01 mm, center 0.05 mm, normal 0.1 degree.

## Checks

- NIST CTC-01 with the numbers of two faces exchanged is refused, and the message says where the face went.
- CTC-01: 117 faces measured in 1.3 s. Areas of planes and cylinders are exact, and all faces add up to the area of the fine mesh.
- Bearing on an imported bore against the same native plate: displacement within 0.3 %, peak stress within 1 %.
