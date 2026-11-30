# BREPBench kernel session backlog

## Baseline

The November 30 Windows replay pinned Aetheris at `9f2da7bcef80` and used the
BREPBench adapter from [PR #260](https://github.com/bmander/brep-bench/pull/260).
The 597 cases yielded 89 STEP-graded passes, 55 refusals, one wrong result, one
crash, and 451 cases without Aetheris implementations. The raw replay is
`artifacts/local/brepbench/pr-corpus.json`. The preceding
[STEP orientation replay](brepbench-step-orientation.md) records the broad
export defect already fixed.

An absent adapter case leaves the kernel capability untested. Refusal text can
also age out. For example, the `parts/star-handle` refusal predates drafted
`Extrude`, so its outline and exact draft need a fresh probe before assigning
kernel work. A reported pass with a workaround can still identify a native
operation gap, as with the hairline slot and box intersection.

## First two sessions

### First fixes

The cubic dome now returns
`firmament-revolve-profile-curve-materialization-not-supported:dome:Dome`
through the normal compiler result. The bench records a refusal. Cubic
revolution remains a geometry backlog item.

Standalone cylindrical helices now fit a circular normal section and its
screw motion with non-rational polynomial patches. The bench passed both
helical pipes using the standard 1 ppm tolerance and the emitted STEP.

| Case | STEP faces | STEP size | Build time | Volume error | Area error |
| --- | ---: | ---: | ---: | ---: | ---: |
| Three turns | 98 | 0.60 MB | 1.78 s | 0.01570 ppm | 0.00789 ppm |
| Forty turns | 1,282 | 8.29 MB | 13.13 s | 0.01570 ppm | 0.00786 ppm |

The patches use degree eight in each direction so STEP reimport can certify the
trim curves by their Bézier boundary control hulls. The existing independent
dense lift tests also pass. The local BREPBench replay is in
`artifacts/local/brepbench/kernel-fix-final/grade.json`.

The Release build and 68 focused checks passed. The full Release lane had 17
failures. Ten display tests passed in isolation, five NIST audit snapshots
reproduced with identical hashes at clean `9f2da7bc`, and two Mold fixture checks
reproduced a Windows line-ending mismatch on the clean checkout.

### 1. Revolve admission, pole topology, and STEP winding

- **Original crash.** `spline/revolved-cubic-dome` threw
  `IndexOutOfRangeException` in
  [ResolvedProfileRevolveEmitter.cs](../../../../Aetheris.Kernel.Firmament/Materializer/ResolvedProfileRevolveEmitter.cs#L132).
  The profile accepts a cubic. The revolve endpoint helper returns an empty
  array for that curve family, and the B-rep path indexes its first element.
  The emitter now checks the curve family before topology construction. Closing
  the geometry gap requires a cubic generatrix, a collapsed pole and a base cap
  on a full turn.
- **Analytic witnesses.** Use `boolean/hemisphere` for a spherical patch and pole,
  and `parts/turned-shaft` for a stepped line/arc meridian, shoulder and toroidal
  fillet. Use `boolean/napkin-ring` for the sphere-to-cylinder trim away from the
  axis. An alternate native revolve for the latter emitted STEP that the grader
  rejected at cylindrical face #43. The conical-thickening trial rejected
  conical face #29 of `thicken/cone-frustum`. Both are orientation/trim probes.
  The two face-level rejections have yet to be reduced to a common code defect.
- **Exit test.** The cubic input has a regression for the crash, the admitted
  analytic cases produce outward closed STEP with the expected measures, and a
  qualified cubic pole case passes. Preserve rejection of unsupported meridians.

### 2. Helical pipe geometry accuracy

- **Original wrong result.** For `sweep/helical-pipe`, the grader found one
  solid and measured **593.578164 mm³** against **594.048305 mm³**, and
  **1193.909093 mm²** against **1194.379795 mm²**. Relative errors are
  approximately 790 ppm and 394 ppm. The case calls for 1 ppm.
- **Cause.** [WireCoils.cs](../../../../Aetheris.Kernel.Firmament/Materializer/WireCoils.cs)
  exported cubic approximations of the section and longitudinal surface. The
  ideal wire-volume formula uses the mathematical path, while the grader
  measures the exported surface.
- **Exit evidence.** The repaired standalone helix passes both STEP volume and
  area checks with the original authored dimensions. The emitted surface also
  passes the normal-section regression and independent STEP trim checks.

## Analytic face composition

Face-based `Compose` resolves a single shared circle from construction
supports and emits one shell with one rim edge and two face-local trims. The
lens takes the inside sphere regions, while the overlapping-sphere exterior
takes the outside regions. The pocket uses the box top outside the rim and
reverses the spherical bowl's orientation.

The real CLI builds the three canonical models under
`fixtures/Canonical/BoundaryCompose/`. BREPBench grades the resulting STEP
as one solid in each case.

| Case | Faces | Volume (mm³) | Area (mm²) |
| --- | ---: | ---: | ---: |
| `boolean/sphere-lens` | 2 | 108.908545 | 125.663706 |
| `boolean/spheres-union` | 2 | 938.289006 | 502.654825 |
| `boolean/sphere-pocket` | 7 | 3738.200612 | 1678.539816 |

The unequal off-axis lens also passed STEP grading. A spherical pocket deeper
than a hemisphere matched the analytic volume and area.

The Release build and seven boundary-composition regressions passed. The full
lane had 14 failures. Seven display checks passed in isolation, and the five
NIST snapshots and two Windows fixture line-ending failures matched the
previous baseline.

`Pocket<Spherical>` can place a bowl on a size-based box's top face from a
face-local point, sphere radius and depth. The construction sphere's center is
the entry point plus `(radius - depth)` times the outward face normal. The
shortcut lowers to the stock and bowl face requests, so the traced-face planner
checks the rim and breakout and builds the same shell. The canonical shortcut
fixture passes BREPBench STEP grading with one solid and seven faces.

The Windows gate passed with 7,015 tests and two skips. The two Mold tests now
compare fixture text across line-ending conventions. The Windows NIST hash
overrides were regenerated for the five exports identified by the STEP
projection change. The local Windows full lane uses the existing serial
release qualification schedule to avoid display-test contention.

### Remaining Boolean-category refusals

The hemisphere resolves a single plane–sphere circle. `CurveSet3` resolves the
two sphere–cylinder branches for the bores and the four half-ellipses for the
crossed cylinders. The offset bore fits its STEP curves to the analytic
intersection with a cubic Hermite remainder bound. Its spherical faces use
native parameter charts for display tessellation. The two crossed-cylinder
recipes keep opposite wall regions and share the same two intersection vertices.

| Case | Faces | Volume (mm³) | Area (mm²) |
| --- | ---: | ---: | ---: |
| `boolean/hemisphere` | 2 | 261.799388 | 235.619449 |
| `boolean/napkin-ring` | 4 | 268.082573 | 402.123860 |
| `boolean/offset-hole-sphere` | 8 | 29240.844400 | 6171.861947 |
| `boolean/steinmetz-common` | 4 | 666.666667 | 400.000000 |
| `boolean/steinmetz-union` | 12 | 4045.722314 | 1799.114858 |

All five STEP files passed independent grading and reimported as closed,
consistently oriented solids. Rotated axes also passed for the offset bore and
both crossed-cylinder models. The 597-case replay on BREPBench `015d5d5` with
a local fixture overlay yielded 100 passes, 48 refusals and 449 missing cases.
The `boolean` category has 22 passes, zero refusals and 15 missing cases.
Raw results are in `artifacts/local/brepbench/analytic-crossings/replay.json`.
The full Windows Release lane passed with 7,024 tests, two skips, and zero
failures.

## Follow-on kernel sessions

Each row names a bounded opening scope. Keep the existing bounded solid
operations. General solid Booleans are outside the Aetheris roadmap for this
corpus. A case that depends on a general solid Boolean remains a refusal unless
an admitted construction expresses that geometry.

| Session | Kernel gap and first witnesses | Exit evidence |
| --- | --- | --- |
| 4. Contact, scale and topology changes | Tie handling, coincident/tangent intersections, sliver preservation, poles and empty/split results. The original `tangent/hairline-slot` cut silently produced a cube, while the profile workaround passes. A trial of `tangent/cylinder-bored-to-a-thirty-thousandth-wall` reported crossing loops despite every sampled inner vertex being inside. | Native cut retains both slot walls and its floor. Thin concentric loops remain distinct. Check an equivalent enlarged case and an adjacency that should still reject. Carry these checks into every modeling session. |
| 5. Edge finishes and face-selective draft | Circular-rim fillet routes, selecting internal rim loops, multiple finishes with preserved selections, unequal setbacks, and blends that consume a cap or adjacent face. Start with `fillet/cylinder-rim`, `chamfer/box-top-asymmetric`, and `draft/box-one-side` through native feature paths. | Finish the named edge or face on the original body, preserve unrelated supports and measure the result. Add one consumed-cap witness before generalizing to variable laws or complete networks. |
| 6. Offsets, shells and thickening | Existing hollow constructors cover specific prismatic stacks and revolutions. General work needs offset supports and joins, adjacent openings, closed cavities, and correct topology after a wall disappears or a body splits. Start with `offset/box-grown`, `shell/box-hollowed` and `thicken/cone-frustum`. | Verify rounded offset joins, inward void-shell orientation and volume subtraction, and sheet thickening with exact conical supports. Then test collapse and split events. |
| 7. Profiles, lofts, sweeps and NURBS surfaces | Profile correspondence across changing span counts, ruled versus guided lofts, hollow section transitions, cubic spatial paths, trimmed rational surfaces and patch sewing. Existing SectionChain and Loft are starting points. First witnesses are `loft/square-to-octagon`, `sweep/hollow-reducer`, `spline/pipe-on-planar-cubic`, and `nurbs/bezier-dome`. | Establish bounded correspondence and topology, qualify exact or measured-error carriers with matching B-rep trims and pcurves, and pass STEP grading. |
| 8. Sweeps of solids and machining | A moving solid needs a swept-volume boundary. Begin with translation of a convex body, then add rotational and screw envelopes and trim them against the stock. Use `swept/box-slid-aslant` and then `swept/torus-screwed-through-rod`. CNC cases build on this path. | Qualify a closed swept volume for translation and one native cut using a rotational or screw envelope. Test end caps, self-intersections and envelope transitions. |
| 9. Direct edits and integration | Face move/delete with support extension, hole resizing through topology changes and support-limited features. Start from the finished body in `edit/block-top-moved-up` and extend its bore along with its walls. Use Benchy for external STEP import/re-export and the teapot for patch construction and sewing. | Verify the actual edit preserves unaffected faces and updates the bore correctly. Compare reference-shape measures and boundary integrity through STEP. |

The largest concentrations of open cases are swept solids (89), offsets (62),
direct edits (53), tangency (44), shelling (40), fillets (41), and chamfers
(39). These are category totals, with both missing implementations and known
refusals included. For coverage work, test current admitted routes before
assigning each unimplemented case to a kernel feature.

## Shared verification

For each session, pin both source revisions and preserve a minimal source
witness. Build and inspect through Aetheris CLI, then replay the witness with
BREPBench's STEP grader and the case's declared tolerance. Keep closed-shell
orientation, measure accuracy and authored-operation coverage in the evidence.
Run the Aetheris test lanes for kernel changes and the full adapter replay
before further external review. Mark equivalent constructions using the
[BREPBench rules](https://github.com/bmander/brep-bench/blob/b5e1277ad65c808515a5d5f7968017e73cbad6cb/SPEC.md#an-implementation).
