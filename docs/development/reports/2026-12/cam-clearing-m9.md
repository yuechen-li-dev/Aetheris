# M9 · Adaptive clearing around the bearing mount hub

Keep short returns as the default. The outside-in contour takes most of the spikes out of angular contact. Adjusting the advance at twelve turns brings the sampled peak down another 11.5° for 12.2 seconds of additional programmed feed time. At the same rates the adaptive job takes 7.60 minutes longer than short returns.

## Same Ø12 cutter, stock and pass order

| Strategy | Peak | P95 | Hub rough travel (m) | Hub air feed (m) | Job travel (m) | Job feed (min) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Original raster | 180° | 135° | 18.07 | 1.716 | 44.63 | 72.61 |
| M8c short returns | 180° | 135° | 16.98 | 0.096 | 43.51 | 70.42 |
| Fixed contour | 80.5° | 66.5° | 22.25 | 1.611 | 48.87 | 77.82 |
| Adaptive contour | 69° | 66.5° | 22.39 | 1.257 | 49.01 | 78.02 |

Contact is the occupied angle on the advancing half of the cutter at the first roughing depth. P95 is weighted by feed distance. The table uses an independent geometric replay. Local travel includes links within roughing and excludes incoming setup transfers. Job travel includes rapids. Feed time sums distance divided by programmed rate. The estimate excludes acceleration, rapid time, tool changes and spindle transitions.

Short returns remove most of the air travel but still run into stock across the full leading half of the tool. The contour pays for lower engagement with extra distance around the corners. Adaptation improves the peaks as the stock front approaches the hub. P95 is unchanged from the fixed contour.

## What the compiler does

The study accepts one open circular island in rectangular stock. It advances one side at a time, rolling around the remaining corners and joining the compensated hub circle on common tangents. A final exact contour clears the wall allowance boundary. The first side enters from outside. The other roughing levels repeat the same XY path. Existing pocket, finishing, scheduling and posting code consumes the result.

For each quarter turn the planner probes the proposed moves and the outgoing tangent against the current swept stock. The nominal straight-cut angle is acos(1 − step-over / tool radius). Above the rounded-up target plus 2°, the planner tries up to six 10% reductions, retaining improvements. It commits the chosen section to the stock field before planning the next turn. Including the tangent matters when the next move starts with an arc on the protected circle.

The contact target is soft. The planner samples one ray per degree at twice the grid pitch along the path. In this job the pitch is 0.2 mm. The independent Python check uses 0.5° rays at most 0.25 mm apart along the feed and measures distance to the prior trimmed arcs and segments directly. The planner measured 180°, 180°, 81° and 68° respectively. Neither sampling method proves a continuous maximum.

## Checks and reproduction

Use copies of `fixtures/Canonical/CNC/bearing-mount-production.firmament` alongside the original to preserve relative imports. Enable `islandRoughingOptions`, `islandFloorOptions` and `passOrder: "MinimizeToolChanges"`. In the setup, omit `islandClearing` for the default or set it to `"Raster"`, `"Contour"` or `"Adaptive"`. Use separate output directories.

```sh
aetheris lock <source>
aetheris build <source> --post linuxcnc --output <package> --json
python scripts/qualify-cnc-clearing.py <package> ...
python scripts/qualify-cnc-linuxcnc.py --rs274 <interpreter> <package> ...
```

The contact check needs NumPy. Open the package's `review.html` to compare the trials and replay the selected path. The production example retained its M8c program hash when the field was omitted.

- All four posts passed stock replay. The local sampled hub removal was 173,080.576 mm³ in each trial. The selected roughing path must also match the raster's residual height at every grid column. The adaptive cut preserved the 0.2 mm wall allowance with zero missed points in 311,296 coverage samples.
- With a Ø6 rougher the independent peak was 71°. Shifting the work origin by (2, −3) mm gave 69°. Moving the hub to (2, −4) mm gave 68.5°. Each variant passed posting and stock replay.
- LinuxCNC's rs274 replay agreed on all seven programs to within 0.00005 mm in printed coordinates. The main adaptive program had 927 straight feeds, 542 arc feeds and 97 traverses. Feed time differed by less than 0.001 seconds from the compiler estimate.
- The affected test lane passed 7,097 tests in 21 projects. The targeted CLI CNC run passed 75 tests including slow cases. The swept-stock suite passed seven. These counts overlap.

This is a software comparison on a repeated +Z section. Multiple islands, enclosed adaptive pockets, a continuous engagement bound and machine dynamics remain open. The measurements do not establish cutting force, physical cycle time or an allowable feed increase.

## Reducing air feed around the hub

M9b keeps the same `islandClearing: "Adaptive"` setting. Once the shorter sides reached the hub, the original spiral followed the same arcs on every lap. A shortcut across an arc would cut the protected wall. Starting on the side farthest from the hub and leaving a shrinking radial band gives the later passes material to remove on those arcs.

| Bearing mount, Ø12 | Hub air feed (mm) | Local feed (mm) | Job travel (m) | Job feed (min) | Fine peak |
| --- | ---: | ---: | ---: | ---: | ---: |
| M8c short returns | 95.66 | 15,785.24 | 43.51 | 70.42 | 180° |
| M9 direct adaptive | 1,256.98 | 21,948.34 | 49.01 | 78.02 | 69° |
| M9b tapered adaptive | 9.89 | 21,750.78 | 48.92 | 77.75 | 68.75° |

Across five depths air feed fell 99.2% from M9 and 89.7% from M8c. Each level retained about one empty bin on entry and one near the end of the rim. The two adaptive jobs differ by only 197.56 mm of rough feed. Most of the improvement came from distributing the same material across more of the path. The job saved 16.46 seconds of programmed feed relative to M9 and still took 7.32 minutes longer than M8c. Short returns remain the default.

The two quarters meeting at each short side share a support circle. Its excess radius scales with the smaller remaining inset of the adjacent long sides, accounting for the next full step. The taper falls to zero at the compensated rim. The planner tries a narrower band if the first fails to improve the direct path. JudgmentEngine requires less air feed, feed distance and local travel, no increase in sampled peak and the same residual field as raster. The contact probe can refine the stock grid by up to 2× in each direction for a small cutter. Coverage and air metrics retain the original pitch.

The default independent check reported 68.5° on the new path. To repeat the finer check with 0.125 mm spacing and 0.25° angular samples, use the posted package from the steps above.

```sh
python scripts/qualify-cnc-clearing.py --fine --max-peak 69 <package>
```

The command exits nonzero above the requested peak. The M8c control is an intentional failure for this check. The bound applies to sampled first-depth contact on these fixtures. The compiler has no universal 69° guarantee.

The shifted work origin reproduced 9.89 mm of air feed and 68.75°. The eccentric hub dropped from 1,677.10 to 546.37 mm at 68.5°. With the Ø6 rougher the initial contact grid missed a 69.25° peak. Refining the grid and taking the half-width taper gave 798.38 mm at 68.5°. The full band cut less air on that job but increased travel, so the planner rejected it.

All four adaptive posts and the rebuilt M8c control preserved the 0.2 mm allowance, passed stock replay and missed zero of 311,296 sampled points per hub. M8c reproduced its original program hash. LinuxCNC replayed those five programs and the archived M9 control. The largest printed coordinate difference was under 0.00005 mm.
