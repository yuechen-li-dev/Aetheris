# Compensated planar milling paths on the bearing mount

The CNC compiler now offsets normalized Compose removal boundaries with the existing line and arc offset routine. It generates depth-indexed raster and contour chains for isolated rounded rectangle pockets and a circular island in open rectangular stock. The HTML review replays the serialized moves. The planner refuses an unsupported feature independently.

## Replay

```sh
aetheris build fixtures/Canonical/CNC/bearing-mount.firmament --output artifacts/local/cam-m2 --json
```

Open `review.html` and compare **Inspect contact** across stages. Both CLI validation and build returned three planned features and no refusals. Chrome playback, seeking, contact zoom, Z selection and all three stages worked. The 390 px viewport had no horizontal overflow.

| Region | Rough radius / last Z (mm) | Finish radius / floor Z (mm) | Nominal stock after roughing (mm³) | XY travel across stages (m) |
| --- | --- | --- | ---: | ---: |
| Left pocket | 0.8 / −23.9 | 2 / −24 | 185.94 | 2.084 |
| Right pocket | 0.8 / −23.9 | 2 / −24 | 185.94 | 2.084 |
| Hub exterior | 25.2 / −17.9 | 24 / −18 | 1633.97 | 68.330 |

Minimum analytic cutter clearance was 0.2 mm on roughing and zero on finishing. A separate 0.2 mm grid found zero missed points in 341,544 rough and 343,304 floor samples across the three XY patterns. Each repeated depth shares the same pattern. This check can miss small gaps. The two tangent raster rows now belong to the full-width strips alone. The hub floor still consumes 30.94 m at a 0.4 mm step-over.

The sample Ø4 finisher flute changed from 12 to 16 mm to span the 14 mm hub wall. Regressions cover the old short flute, short stickout, a collapsed R4 offset, translated setup origins, tangent duplication, serialized moves and independent clearance samples along each move.

Release builds and scoped `fast` lane passed, with 722 CLI, 30 FrictionLab and 2,071 Firmament Language/Profile tests. No slow corpus or full release run.

## Verdict

Compensation works for both inward and outward offsets on this job. The review assumes exposed feature tops, free space beyond the blank and clearance lifts between chains. It does not qualify entry, linking, workholding, stock evolution or machine execution. See the [CNC guide](../../../public/firmament/cnc.md).
