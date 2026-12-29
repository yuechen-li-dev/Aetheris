# K8e · Cutting STEP faces with openings

**Keep the C# hybrid for bounded plane sections.** The CLI can now cut through a window in a curved roof and trace the remaining material. A hidden loop no longer disappears just because another branch was easy to find. Singular contact and periodic seams still need separate work. No automatic Boolean routing changed.

[Replay instructions](../../../../Aetheris.Firmament.FrictionLab/SsiLab/README.md#k8e-step-sections) · [K8d experiments](kernel-k8d.md) · [Research review](../../proposals/ssi-research.md)

## How the cuts compare

Three FreeCAD AP242 solids exercise the full path from a file through `aetheris analyze section` to oriented loops and SVG. The polynomial roof is z = 5 + (x² + y²)/100 over a 40 × 36 mm block. One solid has a rectangular window, another has two, and the third has a cylindrical bore. The exporter used generic face bounds. Previously all three stopped at `Importer.LoopRole.UnsupportedSurfaceForHoles.BSplineSurfaceWithKnots`. These are controlled files, not a random sample of supplier data.

| Input | Regular cuts | Largest perimeter difference from FreeCAD slice |
|---|---:|---:|
| Three roofs at 11 heights each | 33/33 | 0.00000013 mm |
| Existing G2 plateau at 5.8, 6.75 and 7.8 mm | 3/3 | 0.00000066 mm |

All 36 agreed on closed-loop counts with FreeCAD 1.0.2's slice operation. The plateau initially returned zero loops. Bounding the projected derivative slopes instead of demanding that each direction dominate its own axis admitted the steep transitions. The three additional roof cuts exactly at the apex returned `spline-section-singular-projection`. The CLI can retain loops from other faces. Treat that output as partial.

A separate analytic check clips straight and circular edges against the roof disk. The worst perimeter difference over the 33 regular roof cuts was 0.00000247 mm. All 13 probes per emitted segment straddled the analytic material boundary within 0.0001 mm. Sampling is evidence, not a global error bound.

### A missing arc in the reference

At 5.57 mm on [the double window](../../../../fixtures/Canonical/Surfacing/section-double.step), FreeCAD's finite-plane `section` and its `slice` disagree. Both are OCCT paths. Counting chains alone misses this.

| Method | Total length, mm |
|---|---:|
| Analytic design | 235.981846 |
| Aetheris | 235.981844 |
| FreeCAD slice | 235.981844 |
| FreeCAD section | 203.180927 |

At radius r = √57 the left window removes a minor arc. The surviving length is 200 − 2√8 + r(2π − 2 acos(7/r)). The plane section lost about 32.801 mm of that contour. It recovered the arc 0.00001 mm above and below this height. Changing the plane width from 80 to 60 or 140 mm did not recover it at 5.57. The replay records the disagreement. Across the other 35 regular cuts the largest sampled distance to the finite-plane section was 0.000097 mm.

## Discovery and fitting

| Same 31 plane/NURBS cases | Passed | Incomplete or wrong | Unsupported or refused | Classification only |
|---|---:|---:|---:|---:|
| Previous C# | 3 | 21 | 7 | 0 |
| C# hybrid | 21 | 0 | 9 | 1 |

All other 88 dispositions stayed unchanged on input digest `dd23810f6049a2863060efd13cb95cd9b62d6b54af68f1615f3f1ea658768b40`. Across 119 pairs there were 29 passes, 73 unsupported, 13 refusals and four classifications only. K8d's Python experiment reached 27 passes on the 31. This port limits elimination to quadratic fibers. It does not reproduce the more expensive symbolic treatment of higher degrees or repeated factors.

1. Split the signed distance numerator into Bernstein spans. Discard one-sided spans with no contacts. Try a monotone direction, then isolate quadratic turns, then subdivide under a budget. Order roots along each fiber and join arcs by UV incidence.
2. Fit synchronized cubic spans in space and on each surface. Test both lifts and scale the fit tolerance down for small loops. A pure absolute limit could flatten the loop and still pass.
3. For an injective polynomial chart, find events on the actual line and spline trim edges. Match in space and keep intervals by projected parity. Account for declared STEP accuracy in event matching, capped at 0.00001 mm, independently of the fit tolerance. The section arrangement uses sampled lines and arcs. The bounded API retains both parameter curves.
4. Use the same edge events on neighboring planes and axial bores. Orient nested contours by containment.

The existing sculpted housing exposed two boundary assumptions. Its 100 × 80 mm crown cannot fit in the old 20 × 20 mm plane window. The regression now requests the full plane and separately checks the narrow-window refusal. At z = 20 mm all four active control rows on the first cubic span are on the plane. Returning only perimeter curves missed a coincident region. On the raised middle between u = 0.3 and 0.7 the same plane yields exactly two boundary curves.

## Remaining risks

The six extra contact probes were exploratory. Window touches at 5.49 and 5.64 mm, a bore touch at 5.64 and outside contacts at 8.24 and 9 produced ambiguity or open-chain diagnostics. At 6.44 the bore was fully inside the removed disk and the section returned the correct radius of 12 mm. General tangencies remain unqualified.

Next, distinguish crossing and touching events on shared trims before pairing endpoints. Test each side of contact and the exact event separately. Keep fold, unsupported trim, periodic seam, narrow plane window and resource-limit refusals explicit. The CLI approximation is for section analysis. The current tests do not establish a watertight Boolean split.

## Verification

The Release `affected --include-slow` lane passed across 23 projects with 8,692 tests passed and two skipped. The opt-in Sculpting suite passed separately in Modules (24) and CLI (32). The final replay preserved all 119 corpus dispositions and all 39 STEP comparison rows. This was a local development check. The full release lane was outside this pass.
