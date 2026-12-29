# K7 — bounded surface intersections and experimental cylinder fitting

On a 5 mm radius cylinder, the old intersector accepted a plane trace that lifted **7.071 mm** away from the 3D circle and reported zero error. It also omitted oblique and axial sections. The first nine regression cases all failed at `78e45897`. The largest sampled lift error in the repaired eight-case comparison was **4.87 × 10⁻⁸ mm** (rounded up).

## Section evidence

The [comparison runner](../../../scripts/kernel-differential/README.md#k7-sections-and-reconstruction) checks 129 positions per branch against the plane and cylinder equations, the height window and both surface traces. It checks closure and winding for complete curves and matches open endpoints independently of order and direction. The comparison budget was 10⁻⁷ mm. There were 32 observations across Aetheris, CADability 2.1.0, ShapeIt ca56330e and OCCT through OCP 7.8.1.1.post1.

| Plane on the radius 5 cylinder | Aetheris | OCCT section | CADability and ShapeIt dual curves |
| --- | --- | --- | --- |
| z = 2, both normal directions | One circle each | Same | Same |
| 0.6x + 0.8z = 1 | One closed ellipse | Same | Same |
| 0.8x + 0.6z = 0, −2 ≤ z ≤ 2 | Two arcs | Two arcs | One full ellipse each |
| x = 2 or 4.99999 | Two lines each | Same | Same |
| x = 5 | Tangent contact, zero cuts | One line | One line each |
| x = 5.00001 | Empty | Empty | Empty |

On the clipped ellipse, the four endpoints must be at z = ±2, x = −0.75z, y = ±√22.75. Aetheris matched within 2.4 × 10⁻¹⁵ mm. The full ellipse exceeds the window by 4.667 mm even though its traces agree to floating-point precision. This observation concerns `GetDualSurfaceCurves` at the supplied bounds. A caller may still trim the result. Likewise, a line from a section API at tangency does not imply that a Boolean would cut there.

Aetheris now clips plane pairs to both windows and constructs plane–cylinder curves in the actual support frames. The oblique cylinder trace uses piecewise cubic Hermite interpolation of its cosine height. A bound of |amplitude| × step⁴ / 384 consumes at most half the error budget before roundoff. An exhausted span budget refuses the result. Each returned branch in these paths measures 65 pairs of lifted points, including both ends. The clamped polynomial spline boundary path projects control points directly. The unit tests also reverse the supports and sample between the old polyline points.

The scope is limited to one cylinder turn, possibly split at its seam. An axial offset differing from tangency by a nonzero amount within tolerance stays ambiguous. An isolated point at the trim yields no curve. The spline case recognizes boundary isocurves on a supporting plane. It does not clip them to a finite plane face or trace arbitrary spline interiors. These results do not qualify a new solid operation.

## Reconstruction evidence

The [experimental CLI probe](../../public/experimental/cylinder-fit.md) fits the source side wall about a supplied axis and measures radial extrema over each triangle. The samples use centre (12, −7), radius 5 mm, z from −8 to 8 mm and tolerance 0.01 mm. All five OBJ remeshes succeeded.

| Sides | Vertex RMS (mm) | Worst facet error (mm) | Unresolved triangles |
| ---: | ---: | ---: | ---: |
| 12 | < 3 × 10⁻¹⁵ | 0.170371 | 24 / 24 |
| 48 | < 3 × 10⁻¹⁵ | 0.010705 | 96 / 96 |
| 64 | < 3 × 10⁻¹⁵ | 0.006023 | 0 / 128 |
| 128 | < 3 × 10⁻¹⁵ | 0.001506 | 0 / 256 |
| 128, one generator displaced inward 0.1 mm | 0.008735 | 0.097709 | 4 / 256 |

For the regular samples the worst error matches 5(1 − cos(π/n)). The dent shifted the fitted radius to 4.9992265 mm. The global RMS passed but faces 0, 1, 254 and 255 exceeded tolerance. A successful fit still leaves angular coverage, missing regions and topology unverified. No fitted surface was promoted.

## Verification

The affected Release lane with Sculpting passed 6,657 tests across 16 projects. It excludes Slow, SlowCorpus, Release-category and CNC cases. After adding the point-only trim guard and three regression cases, the module and reconstruction suites passed again (154 and 29 tests). The external comparisons and the five CLI cases were replayed separately.

## Decision

Keep both surface traces and the 3D curve in every comparison. Check the accepted region separately. For reconstruction, retain original triangle identities and treat local failures as unresolved even when a global score passes. The next useful experiment would be a trimmed spline interior with two known branches and a controlled transition through tangency.
