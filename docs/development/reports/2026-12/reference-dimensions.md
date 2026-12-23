# Reference dimensions and published hole sizes

## Hole sizes

`diameter: bore` with `Static bore: Length = 8mm tol +0.10mm -0.05mm` exported no PMI unless a `Pmi` record repeated it.
The author had stated a requirement and the file lost it without a message. Such a hole now publishes its size.

The record is made where PMI is bound (`FirmamentV2Parser.HoleSizes.cs`), from the tolerance the value carries, not from
the geometry. A plain `diameter: 8mm` still publishes nothing. It works through Features, Templates, Records and
Patterns, on Box, Extrude and Compose bodies. Holes with one value form one requirement with a quantity.

## Reference dimensions

Helios could only label faces, and every size needed a tolerance. `Reference` is a record without a number. The compiler
measures the built body, so a reference cannot disagree with the part. STEP carries the CAx-IF form that the NIST files
use, `('dimensional note','auxiliary')`; imported ones are now recognised too.

### Why there are three forms

A requirement holds faces, not edges. So the question for each edge is whether its length is a distance between two
faces. Over the exact NIST parts:

| Edges | Total | Equal to a face distance or a full diameter |
|---|---|---|
| Straight | 4,681 | 1,450 (31%) |
| Circular | 3,593 | 1,479 (41%) |

The others end on a fillet, chamfer or slanted face, or are arcs. Labeling only the first kind would refuse two picks in
three. Hence `between` and `target`, which name faces, and `edge`, which names only the edge.

### Promotion

Detecting that a reference can become a requirement is exact: `between` and `target` name the same faces as `Distance`
and `HoleDiameter`, and Helios compares them with the datums. Changing the record automatically is not safe, because the
missing piece is the tolerance, which the model cannot supply. Declaring a datum would either break the build or invent a
number. So Helios marks the reference as measured from the datum and opens the toleranced form. The record keeps its
name, and the distance starts at the datum.

## Limits

- Toleranced values publish only from hole diameters. Boss, pocket and stock sizes still need `Pmi`.
- An imported hole split into several faces must be recognised before its reference can take a tolerance.
- A boss diameter can be a reference, but Helios cannot tolerance it; `Dimension` can, in source.
- Two named faces identify 78% of the NIST edges alone. A native edge that they do not identify is refused.
- Ellipses and splines cannot be measured.
