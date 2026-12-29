# K8f · Contacts on STEP face sections

The six contact cuts from [K8e](kernel-k8e.md) now return closed contours. Five previously failed. The sixth returned the correct circle but gave no indication that the bore ended there. Contact is diagnostic. The contour jaw planner refuses it, and ordinary profile construction still rejects point-only connections.

[Replay the experiment](../../../../Aetheris.Firmament.FrictionLab/SsiLab/README.md#k8f-trim-contacts) · [Use the section command](../../../public/firmament/step-import.md#when-a-cut-touches-an-opening)

## What changes at the plane

Each I represents an inner wire and each O represents an outer wire. Two holes meeting at one point keep separate boundaries. Two regions of material meeting at a point count as separate islands. The traces share the point without introducing a connecting edge.

| STEP model | Z in mm | Below | At contact | Above | Touch points |
|---|---:|---|---|---|---:|
| Double window | 5.49 | IIIO | IIIO | IIO | 1 |
| Single window | 5.64 | IIO | IIO | IO | 1 |
| Bore | 5.64 | IIO | IIO | IO | 1 |
| Bore | 6.44 | IO | IO | IO | 1 |
| Single window | 8.24 | IO | OO | OO | 2 |
| Bore | 9 | OO | OOOO | OOOO | 2 |

All 30 cuts passed, including both sides at 0.00001 and 0.0001 mm. Reversing the plane normal retained the roles and contact counts for all six exact cuts. The largest absolute perimeter error against the analytic design was 0.00000220 mm. The maximum sampled residual of the boundary inequalities was 0.000000017 mm over 13 probes per segment. These are observed errors on three controlled solids.

FreeCAD's finite-plane section agreed within 0.001 mm on 27 cuts and its slice on 29. At bore Z = 6.4399 mm the design and Aetheris give 227.395613 mm. The finite-plane section returned 179.445461 mm and slice returned no wires. Slice wire counts matched on 22 cuts. Counts alone cannot resolve whether a kernel traced a single pinched wire or two separate wires. The checker also needed a fix at Z = 9 mm. A side tangent must partition the circle's angular intervals even though it removes no length. Otherwise the midpoint test can discard an entire arc.

## How the result is bounded

- Split the scalar trim at stationary points and check signs on both sides. A stationary inflection still crosses. Pair stationary ends on split rims before counting a touch. Preserve the requested plane.
- At 5.64 mm the fitted bore rim dipped about 2.41 × 10⁻¹⁰ mm below the plane. Its apparent crossings were about 0.000139 mm apart. Report the extremum and deviation as `WithinSourceAccuracy`. The stationary-point allowance uses declared accuracy capped at 10⁻⁹ mm, with a 10⁻¹² mm numerical floor. It does not merge roots by distance along the edge.
- A planar wall splits at a touch without switching occupied sides. Axial rim classification uses the trim resolution. Evaluate Bernstein interpolation with both endpoint weights to avoid false jumps near a square root. Use an interior sample of a boundary segment for nesting.
- Only a witnessed, balanced four-way vertex with two smoothly continuing faces and opposing directions qualifies for special handling during section reconstruction. Trace each material sector and separate repeated visits into simple wires. The SVG marks contacts and JSON lists the source edge, section coordinates and deviation.

The earlier 39 STEP cases retained 35 agreements, one known finite-plane disagreement and three explicit singular-projection refusals. All 119 surface-pair dispositions were unchanged. This work addresses trim contact on regular supports. It does not resolve a singular surface intersection at the roof apex, general periodic seams, arbitrary multiway contacts or Boolean construction.

## Verification

The local Release `affected --include-slow` run passed 6,982 tests across 16 projects without skips. The focused module run also covered the added control for missing contact evidence and inconsistent orientation. Three targeted CNC contour and reuse tests passed separately. The full release lane was outside this pass.
