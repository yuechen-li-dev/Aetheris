# K8a and K8b · Bounded surface intersections

The actionable result is 16 false empty intersections. Aetheris can find a spline boundary lying on a plane, then returns `NoIntersection` if it finds none. A closed curve can lie entirely inside the patch. Start K8c by checking what evidence justifies each empty answer.

## Experiment

[Run the lab](../../../../Aetheris.Firmament.FrictionLab/SsiLab/README.md) on [119 surface pairs](https://github.com/jyviko/ssi-corpus/tree/b04c8a6093a8b3505d865d1dd874ec3879ccb1f9). The [Aetheris adapter](../../../../Aetheris.Firmament.FrictionLab/SsiLab/CorpusCase.cs) calls the bounded intersector at kernel revision `a66d9a4d`. Only the scorer sees expected geometry. No Firmament model, Boolean operation or STEP importer participates. External sources, builds and results remain local and opt-in.

The common comparison uses the corpus Python scorer, approximation tolerance 1e-6, accuracy threshold 1e-5 and the corpus coverage rules. It gives no credit for refusing or reporting a contact type without its geometry. The [SCX loader](https://github.com/tangency-labs/scx/blob/ea04dffbf4098c6c3d5120d498f8e00e39a3b930/crates/scx-ssi/tests/corpus/case.rs) excludes six published Yang cases. The table uses the 113 remaining inputs for every row.

| Common scorer | Pass | Incomplete | Wrong topology | Refused | Label only | Unsupported |
|---|---:|---:|---:|---:|---:|---:|
| Aetheris | 11 | 20 | 1 | 4 | 3 | 74 |
| SolidCore marched points | 112 | 0 | 0 | 1 | 0 | 0 |
| SolidCore fitted B-splines | 112 | 0 | 0 | 1 | 0 | 0 |
| SCX strict, fixed tolerance | 76 | 9 | 9 | 19 | 0 | 0 |

On all 119, both SolidCore paths reproduced the [published 118 passes](https://github.com/tangency-labs/solidcraft/blob/0e4d6e365f5921bdde01d1ca19bf20f742f20333/solidcore/docs/ssi.md#L803-L820). They refused `y23_fig1d_two_quads`, where two patches approach within 1e-8 and separate at second order. I first linked the upstream SSI driver separately while the complete goldens executable built. All 238 JSON answers matched the complete executable after removing elapsed time.

SolidCore's native grader independently counted 118 passes and one error on each path. Its [separate Rust port](https://github.com/tangency-labs/solidcraft/blob/0e4d6e365f5921bdde01d1ca19bf20f742f20333/solidcore/crates/goldens/src/ssi/engine.rs) passed 111, with six incomplete and two topology errors. That port passed the very case the two newer paths refused. I independently graded just that port output with the common Python scorer. It passed with a maximum 3D surface distance of 9.48e-7 and case coverage tolerance 0.01. Compare their treatment of near-coincidence in K8c. This evidence does not justify automatically retrying every refusal.

Aetheris had six additional unsupported inputs for 80 total. Nine passes returned curves and two correctly returned empty. The maximum observed distance between a passing 3D sample and either surface evaluated at the corresponding pcurve parameter was 4.95e-7 or less. Four ambiguous cylinder cases were refused. One plane–cylinder tangency and two plane overlaps supplied a label alone.

## What the scores hide

- The 31 plane–spline cases are the best starting point. Aetheris passed three, fixed-tolerance SCX passed 22 and both SolidCore paths passed 31. Of the 28 spline–spline pairs, the respective counts were zero, 12 and 27.
- Five passing SolidCore fits exceeded 1e-6 when pairing 3D and lifted UV samples by index. The largest gap was 3.02e-6 on `y23_t6_ex2_tangential_arc`, even though the lifted points were within 5.56e-16 of the opposite surface. The [upstream sampler](https://github.com/tangency-labs/solidcraft/blob/0e4d6e365f5921bdde01d1ca19bf20f742f20333/solidcore/crates/goldens/src/ssi/kernel.rs#L284-L339) uses each curve's own interval. Check parameter correspondence before copying the fitter. This diagnostic does not change the corpus grade.
- All 21 incorrect Aetheris answers were plane–spline pairs. [PlaneSpline](../../../../Aetheris.Surfacing/SurfaceIntersectionIr.cs#L154) looks at clamped polynomial boundary control rows and columns. Its empty result [becomes a negative answer](../../../../Aetheris.Surfacing/SurfaceIntersectionIr.cs#L110) even for the unit circle in `c1n_parab_plane_circle`. Four partial boundary answers missed coverage. `c7_offset_planes_1e-7` produced spurious boundaries for distinct sheets inside tolerance.
- [SCX's own scorer](https://github.com/tangency-labs/scx/blob/ea04dffbf4098c6c3d5120d498f8e00e39a3b930/crates/scx-ssi/tests/corpus/score.rs) gave strict mode 86 passes, 18 refusals, seven topology errors and two incomplete answers. It uses feature-sensitive tolerances, different sampling and topology checks, and checks certificates. It counted a touch as sufficient for `c7_tiny_loop_parab_1e-6` at its coverage scale. Fixed tolerance returned a refusal. A passing score alone cannot tell us the loop survived.
- SCX's sampled retry reached 96 passes, six refusals, seven topology errors and four incomplete answers. Ten refusals became passes. Two became incomplete answers, `c2n_quartic_circle` and `y23_fig1d_two_quads`. On `y23_t2_ex3_loop_two_curves`, strict mode accepted all ten local certificates while the overall topology still failed. A local residual cannot establish global coverage.

## Original recommendation

The [K8c review](../../proposals/ssi-research.md) supersedes this starting point. It treats SolidCore as a control and compares discovery strategies before considering a port.

Keep this in FrictionLab. For K8c, trace the plane–patch witnesses through SolidCore's [patch solver](https://github.com/tangency-labs/solidcraft/blob/0e4d6e365f5921bdde01d1ca19bf20f742f20333/solidcore/crates/solidcore-ssi/src/patches/README.md). Compare evidence for excluding a patch, finding an interior component, and returning unresolved at tangency. Use the correct empty offsets and the shared boundary as controls. Measure false answers separately from refusals before considering a production change.

The corpus scorer issued numerical warnings while indexing isolated points. Rechecking those 30 grades with direct distances left every verdict unchanged.

The Release build and all 30 existing FrictionLab tests passed. The external runs exercise sampled geometry only. No runtime ranking or proof of continuous correctness follows from them.
