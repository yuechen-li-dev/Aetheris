# USD B-rep layer, slice 1: exact body storage

Implements the B-rep part of the [USD B-rep layer proposal](../../proposals/usd-brep-layer.md):
`BrepColumnCodec` turns a `BrepBody` into named columns and back, `BrepUsda`
writes them into an untyped `AetherisBrep` scope of a USDA file and reads them
back, and `UsdaParser` reads the USDA subset that Aetheris and other exporters
write. Semantics, STEP export inputs, the display mesh and commands come next.

## What the format stores

Every entity keeps its kernel id and its enumeration order, because STEP export
walks the stores in insertion order. Topology and bindings are fixed-width
integer columns plus offset lists. Curves, surfaces and pcurves are records of
ints, doubles and strings read back by kind. Optional STEP entity ids, pcurve
qualification, spline recovery provenance and shell order are included.

## Exact restore

Rebuilding geometry through public constructors drifted: they re-derive frame
axes and renormalize directions. 26 of 212 corpus bodies changed in the last
bits and 7 exported different STEP. Format 1.0 therefore stores both frame axes,
and `Restore` factories on `Circle3Curve`, `Ellipse3Curve`, `Hyperbola3Curve`,
`PlaneSurface`, `CylinderSurface`, `SphereSurface` and `TorusSurface`, plus
`Direction3D.FromStoredComponents`, take stored values without recomputing them.
They still refuse non-unit directions, non-orthonormal frames and nonpositive
radii, reported as `usd-brep-invalid`.

## Evidence

All 483 Canonical fixtures were compiled; 244 produce a single runtime body.

| Result | Bodies |
| --- | ---: |
| Bit-identical after USDA write and read, STEP byte-identical | 212 |
| Refused: imported STEP bodies with a face-orientation report | 26 |
| Refused: certified cylinder intersection curves | 5 |
| Refused: pcurve recovery report | 1 |

USDA is 1.0–1.5 times the STEP size: 6.6 KB against 5.5 KB for
`inspection-block`, 18.8 MB against 12.7 MB for `five-axis-dome`, and 4.3 MB
against 5.0 MB for `coil-united-with-a-leaning-rod`.

`UsdaParser` reads the scene exporter's `room.usda` (92 prims, 484 attributes),
including `class` prims, relationships, tuple arrays, attribute metadata and
time samples.

Tests: `BrepUsdaTests` (Core: primitives, determinism, tampering, reordered
attributes, crate and version refusals, minor-version tolerance, invalid
directions, foreign constructs) and `UsdBrepRoundTripTests` (Firmament, Slow:
one fixture per stored geometry family).

## Verdict

Meaningful progression. Format 1.0 stores and restores 212 of 244 corpus bodies
exactly. The 32 refusals are named and are the next format additions: the
three import reports (as canonical JSON) and certified intersection curves.

## Lane

`python3 scripts/test-lane.py affected --include-slow`: 20 projects; 19 passed.
`EditableV8.Tests.PhysicalEngineUsesInterfacePlacementAndDimensionalFits` failed
once under the parallel lane, without a retained message. It passed alone twice
and the whole project passed twice (4/4). The demo does not use the new code
paths; the failure is recorded as unreproduced.
