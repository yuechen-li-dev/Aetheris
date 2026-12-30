# L2b â€¢ Large assembly interference

**The conveyor opened in 5.49 seconds in Helios, down from 97.15 seconds.** The last-station collision was still detected.

This follows the [L2a benchmark](large-assembly-indexing.md) on the same [generated assemblies](large-assembly-baseline.md). The test is opening the authored conveyor from a ready Helios workspace with the normal collision policy and display settings. Worker startup, standalone compilation and editor selection are reported separately.

## What the compiler checks

[AssemblySolidOverlap](../../../../Aetheris.Kernel.Firmament/Assembly/AssemblySolidOverlap.cs) rotates the actual mesh once per definition and orientation, then adds each placement's translation to the extrema. A sweep sorts the boxes by their low end on the axis with the widest spread relative to part size. The inner scan stops only when no later box can overlap past the existing contact threshold. The original three-axis test filters the remaining pairs. The surviving pairs return to stable occurrence order before the normal plane, cylinder and mesh tests.

Reuse requires the same ordered geometry, both orientations and the same translation difference. A session uses the definition content keys. A subtraction with a nonzero rounding residual falls back to absolute coordinates. Common rotations are intentionally separate because the sampled search uses world axes. Press fits and thread allowances keep absolute keys including the permitted rings. A positive translated result is checked again in its own world placement before reporting the witness. The separate convex interference proof still runs.

| 10,000 bodies | All possible pairs | Sweep visits | Box candidates | Distinct checks on cold open | Raw overlaps |
| --- | ---: | ---: | ---: | ---: | ---: |
| Conveyor | 49,995,000 | 588,000 | 7,200 | 8 | 0 |
| Last collar offset by 1 mm | 49,995,000 | 588,000 | 7,200 | 9 | 1 |
| Touching boxes | 49,995,000 | 494,901 | 0 | 0 | 0 |
| Penetrating boxes | 49,995,000 | 495,001 | 1 | 1 | 1 |

For these four cases a local replay ran the pre-L2b all-pairs finder and the new finder on the same executed geometry. The ordered raw hits, witness points and depths agreed exactly, with zero unchecked parts. For the collar edit in a live native session, eight previous checks survived and just one new test ran. The reported pair was `Plant.M0099.R7NCollar` and `Plant.M0099.R7Shaft` at [6397.733, 5638.2, 67.336] mm. Undo reused all eight clean checks. One thread and the default schedule agreed.

[Regression tests](../../../../Aetheris.Kernel.Firmament.Tests/Assembly/AssemblySolidOverlapTests.cs) compare the raw findings from an eleven-part assembly with its 55 isolated pairs before diagnostic grouping. They also compare warm and fresh compiles across placement and radius changes. The original checker samples some surface configurations and can miss small overlaps. The comparisons establish agreement on the exercised inputs. Dense overlapping boxes can still require a quadratic number of candidates.

## Production browser

Chrome 159 on the same Ryzen 7 7700X and RTX 3070 ran local production AOT builds in fresh browsers at 1600 Ã— 960 and DPR 1. Timing starts at file input in a ready workspace and ends at Ready with the full visible body count plus two animation frames. This excludes site download and app startup. The editor uses Telos WebGPU with the default mix of meshes and fields, shaded with edges. The separate SDK lane runs in mesh mode with profiling, so the timings are independent.

| Workload | Editor L2a â†’ L2b, s | SDK compile L2a â†’ L2b, ms | SDK overlap L2a â†’ L2b, ms |
| --- | ---: | ---: | ---: |
| Conveyor 100 | 2.40 â†’ 1.57 | 2802 â†’ 1986 | 1019 â†’ 247 |
| Conveyor 1,000 | 10.56 â†’ 1.86 | 10718 â†’ 2308 | 8785 â†’ 265 |
| Conveyor 10,000 | 97.15 â†’ 5.49 | 90808 â†’ 4779 | 86612 â†’ 309 |
| Boxes 100 | 0.64 â†’ 0.67 | | |
| Boxes 1,000 | 1.00 â†’ 0.91 | | |
| Boxes 10,000 | 11.47 â†’ 4.45 | | |

**All three 10,000-body conveyor opens finished under 10 seconds** at 5.567, 5.491 and 5.434 seconds. The table uses the median there and one observation elsewhere. Each open showed 8,400 meshes, 1,600 fields and 51,200 edges. The longest main-thread task fell from 4,062 ms to 766â€“802 ms. Helios now indexes authored materials by occurrence and builds the face list on demand for inspection or isolation. The collision run opened the clean file, then the eccentric variant. The editor marked the geometry as the last good model and showed the exact pair in Problems. Reopening the original cleared the error and the first roller could be picked again. A separate SDK source edit rejected the same collision and recovered.

At 1,000 bodies the SDK took 217, 231, 395, 227 and 267 ms for unchanged, station move, independent bolt, shared bolts and restore. All eight pair checks survived these edits. The bolts do not enter the overlap candidates. The eccentric control exercises an actual change to pair geometry.

**Selection remains separate.** All eight Auto picks on the 10,000-body conveyor hit the intended rollers. The median click still took 1.53 seconds. In the 10,000-box Faces control, the full scene opened and B00 was picked, then B01 missed at whole-scene fit as in L2a. The harness returned failure for that selection test. No part of this change modifies picking.

## Native replay

Release .NET 10, milliseconds through display export. The smaller tiers use three cold processes and nine same-session samples per edit. Larger tiers are single observations. The second number in each comparison is L2b.

| Workload | Cold L2a â†’ L2b | Overlap L2a â†’ L2b | Unchanged | Move | One bolt | Shared | Restore |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Boxes 100 | 938 â†’ 925 | 53 â†’ 33 | 45 | 46 | | | 47 |
| Conveyor 100 | 1326 â†’ 1215 | 206 â†’ 124 | 49 | 58 | 86 | 56 | 83 |
| Boxes 1,000 | 1038 â†’ 1005 | 86 â†’ 34 | 142 | 145 | | | 115 |
| Conveyor 1,000 | 1954 â†’ 1271 | 801 â†’ 122 | 105 | 136 | 240 | 130 | 163 |
| Boxes 3,000 | 1493 â†’ 1199 | 334 â†’ 46 | 457 | 338 | | | |
| Conveyor 3,000 | 2894 â†’ 1506 | 1557 â†’ 164 | 349 | 294 | | | |
| Boxes 3,000 fixed matrices | 1350 â†’ 1086 | 323 â†’ 47 | 205 | 290 | | | |
| Conveyor 3,000 fixed matrices | 2745 â†’ 1333 | 1520 â†’ 136 | 162 | 248 | | | |
| Boxes 10,000 | 3174 â†’ 2340 | 585 â†’ 107 | | | | | |
| Conveyor 10,000 | 6452 â†’ 2749 | 3928 â†’ 243 | | | | | |

The 10,000-body conveyor allocated 1.01 GB cumulatively, down from 5.56 GB. Peak working set fell from 555 to 375 MB. All 212 original native results and ten normalized display packets matched the L2a snapshot, including rejection codes for the negative controls. The snapshot comparison excludes shader cache hit and shader generation timing telemetry.

## Other checks

All 2,512 tests in the affected Aetheris lane with slow suites included passed on the final run. The CLI admitted the 100-body conveyor. Helios passed 34 viewport tests and six browser checks for field fallback, picking and surface inspection, including closing and reopening the inspector with a face isolated. The browser checks used the local editor without a collaboration server. The planetary control picked East.Wheel face 2, triangle 1101 in CPU, WebGPU and GPU-resident modes, with 50 grid hits each.

## Replay

Use the [baseline recipe](large-assembly-baseline.md) to build the native harness and reproduce the normal runs. Save a pre-change snapshot with `summary.py --save` before overwriting the samples. Regenerate the inputs to include the eccentric variant. The collision mode opens the original, offsets one collar and restores the original. The browser flag adds the same sequence after the timed open. Browser flags assume the production SDK and editor have been rebuilt against the current Aetheris checkout.

```powershell
# From Aetheris
python -B scripts/large-assembly/generate.py 1 10 30 100
dotnet build scripts/large-assembly/measure.cs -c Release -o artifacts/local/large-assembly/bin
python -B scripts/large-assembly/native.py line-10000 --mode collision
python -B scripts/large-assembly/native.py line-10000 --mode collision --threads 1
# From HeliosCAD
node scripts/benchmark-large-assembly.mjs editor line-10000 0 8
node scripts/benchmark-large-assembly.mjs editor line-10000 0 1 --collision
node scripts/benchmark-large-assembly.mjs sdk line-10000 0 1 --collision
node scripts/benchmark-large-assembly.mjs editor boxes-10000 0 3 --faces
```
