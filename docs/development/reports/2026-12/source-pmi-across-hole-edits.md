# Source PMI across imported hole edits

Moving or removing a hole on an imported part required `geometryOnly: true`, which dropped every annotation in the
file. On NIST CTC-01 the hole of our own fixture has no annotation at all, so its datums and tolerances were discarded
for nothing. The edits now keep source PMI.

This is separate from the nominal diameters that the V1 boolean exporter used to generate for native holes. Those were
derived from geometry and never held a source requirement.

## Rules

| Source requirement | Move | Remove |
|---|---|---|
| On faces the edit does not touch | carried unchanged | carried unchanged |
| Size or geometric tolerance on the hole | carried, warning | refused |
| Datum feature on the hole | carried, warning | refused |
| Location dimension to the hole | carried if the measured distance is the same, else refused with both values | refused |
| Not classified, or using construction geometry | refused | refused |

A size stays true because the edit cannot change the diameter. A location is measured on both bodies, between axes and
planes. When the source already sizes the hole, no nominal diameter is generated for it.

`Step242PmiTransfer.Rebind` does this from the edit's face correspondence. It does not trust the correspondence: a face
that the edit calls unedited must have an identical surface.

## Evidence

Every hole that `imported-features inspect` lists as movable in the NIST files was moved 0.2 mm without
`--geometry-only`: 105 holes.

| Part | Moved | Refused by the geometry checks |
|---|---|---|
| CTC-01 | 4 | 4 |
| CTC-03 | 10 | 0 |
| FTC-06 | 0 | 10 |
| FTC-08 | 6 | 14 |
| FTC-09 | 25 | 0 |
| FTC-10 | 0 | 4 |
| STC-06 | 0 | 4 |
| STC-08 | 6 | 14 |
| STC-10 | 0 | 4 |

- A separate script, which does not use the Aetheris reader, listed each dimension, tolerance and datum feature with
  the axis, plane and radius of the faces it reaches. In all 51 moved parts none was lost, and only those on the moved
  hole changed place.
- OpenCascade reads all 51 as one valid solid with the volume of the unmoved part.
- No refusal came from PMI. The corpus has no movable hole with a location dimension, so that rule is tested by adding
  one to CTC-01.

The stock check had no bound for a torus or sphere face and so refused every hole in FTC-06, FTC-08 and STC-08. It now
uses the whole torus or sphere.

## Limits

- 54 of the 105 holes cannot be moved that far: a neighbouring face is too close, or a B-spline face or an ellipse edge
  has no bound yet.
- Edge finishes on annotated imports still need `geometryOnly: true`.
- A pattern requirement stays on the whole pattern when one of its holes moves. The warning is the only sign.
- Changing the diameter is still not possible, so a size requirement cannot be contradicted by these edits.
- The CNC characteristic plan finds faces by source identity. New walls have none, so their items show as needing review.
