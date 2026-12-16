# M11f and M11g · Shop controls from part to inspection

[The datum plate](../../../../fixtures/Canonical/PMI/general-geometry.firmament)
uses a typed shop policy for form and orientation alongside an independently
pinned dimensional table. Designers publish the controls and choose the
datum faces. The compiler resolves the zone width, checks the finished
support and checks AP242 readback. Individual values keep precedence.
[Authoring rules](../../../public/firmament/pmi.md#general-geometric-tolerances)
describe the accepted geometry and fields.

## Bearing mount

On a copy of the showcase mount, select ISO2768m edition 1989 and the
plate's FinishMill edition 2. Replace the individual widths on MountingFace,
BoreSquare and HubFace with `General`. Leave both position controls explicit.

| Evidence | Result |
| --- | --- |
| Native build and measure | 20 dimensions and five geometric controls. BoreSquare has a cylindrical zone of diameter 0.01 mm relative to A. |
| AP242 | Control and limit readback passed. A second reference drawing generated from the STEP alone retained the note, zone and datum. |
| Reference PDF, SVG and PPTX | Two sheets with both policy editions, controls and shop notes. The AP242 policy note fits on the axis sheet. |
| CAM inspection | All five controls match the part report. All 37 assignments remain, with no new manual review for the generated note. |
| Native production example | All eight checks proven. The LinuxCNC program matched the pinned size-only job byte for byte. |
| Browser WASM | Pinned and rolling review jobs agreed on limits, 37 assignments and two checks. Neither job had a machine selected or produced a program. |

The automatic dimensioned plate path also put an inherited ±0.2 mm limit
on an 8 mm through hole with a separate ±0.1 mm stock allowance. The
mount still requires reference output. The production planner rejects
`MountSize.CounterboreDiameter` with `drawing-pmi-family-unsupported`.

## Applicability

The bore axis is perpendicular to A and parallel to B. Substituting B in
the perpendicularity control failed on both Compose and Box with Modify.
Selecting a coincident plane, a cylinder for flatness, a plane for
cylindricity or an unrecognized edition also failed. Omitting a pin
followed the current definition. A geometry-only policy worked without
a size table.

The checks establish nominal applicability for named planar and cylindrical
features. They provide no physical inspection results. Complex datum
frames, position, profile, modifiers and patterns need individual limits.

## Verification

`python scripts/test-lane.py affected --include-slow --jobs 2` ran 21 projects
with 7,727 passes, two skips and no failures. A separate run of
`Aetheris.Drawing.Tests` with `AETHERIS_TEST_PDFTOPPM` set passed all 16
tests, including the two optional rendering checks.
