# Incremental roughing stock and engagement on the bearing mount

Build the [unchanged job](../../../../fixtures/Canonical/CNC/bearing-mount.firmament) with the [CNC guide](../../../public/firmament/cnc.md). Compare the rough stage's engagement.baseline and engagement.selected. The example keeps the Ø6 cutter, 0.2 mm wall and 0.1 mm floor allowances.

## What changed

The simulator starts with a CIR extrusion per removal feature. It subtracts ordered flat-end sweeps, including entry ramps and feed links. It integrates newly removed height on an XY grid and retains the same contact calculation for off-grid CIR probes. Lines and arcs use first contact to attribute the volume. Ramps use the last disk contact in each short interval to determine height. The previous nominal wall and floor balances remain separate.

The original pocket raster traced the outer wall twice. Reserving the perimeter for a final contour and starting near the last raster endpoint reduced that overlap. At the island the opposing strips met in previously cleared stock. The planner uses measured air intervals shared across all depths to shorten empty reversals, leaving a bin of margin. It extends neighboring row caps near the seam to preserve blank-edge coverage. JudgmentEngine admits a replacement only when sampled heights match, wall and coverage checks pass and air, feed and local travel all decrease.

## Results

| Rough stage | Original air feed, mm | Selected air feed, mm | Selected strategy |
| --- | ---: | ---: | --- |
| Hub exterior | 1883.54 | 67.36 | ShortReturns |
| Left pocket | 240.96 | 9.93 | ContourReserve |
| Right pocket | 240.74 | 9.93 | ContourReserve |

Across these stages, feed fell from 35.892 to 32.982 m (8.1%). Travel including incoming transfers fell from 37.761 to 34.360 m (9.0%). Estimated air feed fell 96.3%, from 2365.24 to 87.22 mm. Sampled removal was 180219.10 mm³ for both plans. Entry outside the blank and the short margins at reversals still account for some air feed.

An independent NumPy replay of the original and selected job JSON checked each depth, the wall allowance, coverage and final heights. At 0.2 mm it reproduced the reported air distances. At 0.1 mm it measured 2185.26 and 80.26 mm (96.3% reduction). Both resolutions had zero differing final columns. The shifted origin, smaller tools, zero floor allowance and 0.001 mm floor variants all planned three features. Chrome playback, level and stage selection, contact zoom, removal readouts and 390 px width were exercised.

Release builds and the scoped fast lane passed (724 CLI, 30 FrictionLab, 2075 Firmament Language/Profile). Regressions include repeated and deeper recuts, ramp trailing contact, both arc directions, stock agreement, engagement and volume accounting. Slow corpus and full release lanes were excluded.

## Limits

This is a per-feature +Z roughing simulation for the supported flat-end strategies. It assumes exposed tops. Zero sampled removal depends on grid spacing and the maximum 1 mm feed interval. The bars average volume over distance. These checks do not certify continuous coverage, estimate cutting forces or predict machine time.
