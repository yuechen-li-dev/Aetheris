# K8d · Finding the second curve

**Decision.** For K8e, try a cheap Bernstein sign and monotonicity check, then isolate projection events on low-degree patches. Fall back to subdivision when elimination is too expensive. Keep the event graph and fit local Hermite spans. Do this first for a bounded plane section with an inner trim. Leave the production intersector and Boolean routing alone until a real caller improves.

The clearest failure was a perfectly plausible line. The section also contained a little circle. The grid returned the line, so retrying only when the answer was empty would have missed the error. With nested circles we found a second failure. A point can satisfy both surfaces to about 1e-17 and belong to the **wrong circle**.

[Run the experiments](../../../../Aetheris.Firmament.FrictionLab/SsiLab/README.md#k8d-discovery-and-fitting) · [Design and references](../../proposals/ssi-research.md) · [K8a/b baseline](kernel-k8ab.md)

## What was tested

I replayed the C# bounded intersector on all 119 inputs. The Python prototypes cover the 31 plane/NURBS cases. Both runs used input digest `dd23810f6049a2863060efd13cb95cd9b62d6b54af68f1615f3f1ea658768b40` and the K8a grader. The other 88 cases have no new result. The prototype reads control nets, knots, weights and plane frames. Reference surfaces and labels stay outside discovery.

The [frozen design](../../../../Aetheris.Firmament.FrictionLab/SsiLab/holdout.json) has eight chart configurations, seven signed offsets and three windows, plus four controls per chart. The expected line, loop, point, saddle arms, tangent line, boundary and empty set follow from the construction. The oracle checks component counts, incidence, placement, angular coverage and trim ends. One chart subtracts two curved height fields after aligning their known reversed parameter correspondence. General four-parameter SSI remains open.

After looking at the first results I added 40 two-circle tests and 80 precision tests. Those are adversarial follow-ups. I used failures to improve the methods, so these results measure performance on known inputs. The tests belong in the opt-in lab.

## Answers returned

Cells are **pass / wrong / unresolved**. Wrong includes a partial result. An unresolved case earns no credit. The depth-12 methods were expensive on difficult cells, so I used depth 6 for the external comparison.

| Method | Frozen 200 | Two circles 40 | External 31 |
|---|---:|---:|---:|
| Existing C# intersector | — | — | 3 / 21 / 7 |
| Grid 8 | 80 / 114 / 6 | — | — |
| Grid 32 | 130 / 63 / 7 | 14 / 14 / 12 | 21 / 7 / 3 |
| Grid 128 | 137 / 54 / 9 | — | — |
| Subdivision 6 | 94 / 0 / 106 | 10 / 0 / 30 | 20 / 0 / 11 |
| Subdivision 12 | 140 / 0 / 60 | 30 / 0 / 10 | — |
| Winding + subdivision 6 | 110 / 0 / 90 | 10 / 0 / 30 | 21 / 0 / 10 |
| Winding + subdivision 12 | 156 / 0 / 44 | — | — |
| Turning points | 200 / 0 / 0 | 40 / 0 / 0 | 24 / 0 / 7 |
| Depth 4 plus turning points | 200 / 0 / 0 | 40 / 0 / 0 | 27 / 0 / 4 |
| **Root box, turning points, subdivision** (`dispatch`) | **200 / 0 / 0** | **40 / 0 / 0** | **27 / 0 / 4** |

The C# row groups seven unsupported cases under unresolved. Dispatch kept all three previous passes, solved 17 previous wrong answers and seven unsupported cases, and declined the remaining four. It recovered all four tiny paraboloid loops including the 1e-7 case. The 1e-7 offset planes are disjoint on exact input and flagged as inside the 1e-6 band.

## What changed the outcome

- **Sampling.** Grid 32 returned 42 false empties and 21 incomplete nonempty answers on the frozen designs. At 128 there were still 40 and 14. More seeds cannot by themselves account for missing components.
- **Subdivision.** We insert knots in homogeneous coordinates, restrict the plane equation and use rational Bernstein bounds. A strict derivative sign rules out an interior loop. Edge sign variations, corners and whole zero sides govern local connections. A critical box that cannot be settled within budget stays unresolved. Winding gave 16 additional verified contacts at depth 12. It only suggests where to search. Acceptance needs an exact stationary zero and definite Hessian over the cell.
- **Projection.** Take the square-free equation, separate constant-coordinate factors, isolate boundary and turning events over the rationals, and count roots on a transverse fiber between successive events. Follow their ordering in the slab. Retry the alternate projection on ambiguous projection failures. Keep the singularity warning when the gradient is too small. The first implementation returned the external cusp as a regular branch. Retrying the other axis could hide the warning. The revised experiment declines it.
- **Conditioning.** Translating the power basis before conversion to double preserved small loops. SymPy's fast interval refinement cut the slowest two-circle example, `mixed_31_12`, from 1,476 to 14 ms on two runs with the same isolation precision. The profile attributed 2.71 of 2.76 instrumented seconds to root isolation.
- **Branch identity.** Six nested-circle cases jumped between components while passing the lift test. On a regular chord chart, the derivative in the chord-normal direction must retain its sign. Re-predicting 64 affected arcs using endpoint tangents fixed all six. A second reversal is unresolved. Two or more jumps can still escape finite samples.
- **High degree.** Elimination stops above degree four or on large-coefficient biquartics. Subdivision recovered the degree-six circle and the two rational degree-five sections. That fallback is the reason to retain both approaches.

## Are the four refusals fixable?

The cusp needs explicit singular incidence and the coincident plane needs a region result. Two quartics expose a more fundamental decision. Which should a consumer receive when the exact equation and the apparent design disagree below tolerance?

[The contact audit](../../../../Aetheris.Firmament.FrictionLab/SsiLab/contacts.py) evaluates the actual binary controls as rationals. At the four nominal contacts of `c3n_four_points`, the section numerator is between −4.01e-15 and −1.09e-15. At u offsets of ±1e-7 it is positive at every site. By continuity there are at least **eight distinct zeros** in those four disjoint neighborhoods. Four isolated points cannot describe this input exactly. At opposite nominal points of `c2n_quartic_circle` the signs differ, +8.33e-16 and −6.66e-16. Rebuilding the ideal polynomials independently gives one circle and four points as expected. Neither reconstruction was used to score the stored files.

K8e should preserve the distinction between an exact section, contact within an uncertainty band, and unresolved topology. Returning the nominal contact geometry as an exact cut would discard evidence.

## Timing and work

One warm-up per method, rotated execution order, single-threaded OpenBLAS. Solve time covers discovery through assembly. It excludes input conversion, scoring, fitting, process startup and memory replay. Counts below censor completed solves by elapsed time. These are observations from one workstation. A method could exceed a budget before returning a refusal.

| Frozen designs | Median / p95 ms | Pass by 5 / 25 / 100 ms | Cells or slabs | Sample counter | Pending boxes at refusal |
|---|---:|---:|---:|---:|---:|
| Grid 32 | 1.86 / 5.62 | 113 / 130 / 130 | 223,232 | 421,746 | 0 |
| Subdivision 12 | 9.26 / 30.14 | 44 / 132 / 140 | 9,553 | 281,434 | 1,201 |
| Winding 12 | 13.28 / 44.60 | 33 / 131 / 156 | 9,200 | 362,567 | 874 |
| Turning points | 6.92 / 12.36 | 46 / 200 / 200 | 451 | 542,625 | 0 |
| Depth 4 first | 10.85 / 22.60 | 46 / 191 / 200 | 3,741 | 574,152 | 0 |
| Dispatch | 5.83 / 11.17 | 70 / 200 / 200 | 648 | 542,622 | 0 |

Grid 32 also returned 60 wrong answers by 5 ms and 63 by 25 ms. The other rows had zero observed wrong answers. Counters include grid, fiber, winding and correction samples where applicable. They omit symbolic arithmetic and some edge evaluations. Work units vary by method. Median dispatch discovery was 5.02 ms. A separate replay measured a median 85,762 bytes of peak traced allocations per solve and a maximum 1,149,619 bytes. This excludes untracked native allocations.

Dispatch medians on two circles and external cases were 14.39 and 4.47 ms. All 40 two-circle cases passed by 25 ms. External passes at 5 / 25 / 100 / 500 ms were 17 / 24 / 25 / 27. The degree-six circle alone took 420 ms. No cross-language speed ranking follows from these times.

## Precision stress

Vary the clipped loop radius from 1e-6 to 1e-10 in normalized coordinates and include its negative-offset twin. All 80 nominal center gaps are below the 1e-6 mm band. Dispatch resolved the 40 empty cases and 7 loops. The first attempt to narrow the chart by discarding strictly one-signed strips made no net improvement. Splitting each strip along the other axis before bounding it raised the result to **75/80** with zero observed wrong answers. The five remaining loops reached the lab's spatial join floor. Median cost rose from 8.10 to 93.47 ms. Unconditional narrowing resolved 183/200 frozen, 25/40 two-circle and 26/31 external cases. Reserve it for research on unresolved boxes.

## Curve representation

We compared 144 frozen, 40 two-circle and 23 external cases with curves. Preserve each chart boundary and event, fit XYZ and both UV paths on the same knots, and refine with three interior probes per span. Check six other locations against fresh corrected samples, both independent surface lifts, mutual lift distance and direction. Knot interpolation preserves sampled incidence. No interpolant bridges a UV seam. This checks samples within existing charts. It cannot certify a continuous bound or discover a missing component.

Initially two Hermite derivative estimates stalled on nested circles and one refit reached the 64-subspan limit. Retrying stalled evaluations with the tangent predictor and allowing up to 128 subspans gave the following results.

| Representation | Passed | Cubic spans | Largest held-out error |
|---|---:|---:|---:|
| Local Hermite, five-point derivatives | 207 / 207 | 22,281 | 9.12e-7 |
| Synchronized cubic spline refit per discovery arc | 207 / 207 | 39,185 | 9.94e-7 |

Hermite used 43% fewer spans. This measures representation size under the same sampling policy. Derivative estimation costs extra evaluations. A global compression pass was outside this comparison.

## Limits before a kernel port

Exact arithmetic applies to the supplied numbers and selected bounds. It does not recover input uncertainty. Event ordinates, endpoint association, Newton correction and incidence remain numerical. The lab joins by rounded XYZ endpoints at nine decimals and records chart jumps. It assumes injective sheets except for matched seams. Use shared topological event identity for production. The synthetic windows are clipped exactly in a known chart. An external sample outside its plane window leads to refusal. Arbitrary trim loops, certified proximity, coincidence regions and independently parameterized freeform pairs remain unqualified.
