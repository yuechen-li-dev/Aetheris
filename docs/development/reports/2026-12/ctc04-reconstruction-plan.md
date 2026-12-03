# CTC-04 reconstruction plan

Build one editable Firmament solid in the NIST coordinate frame. Use the matching reference STEP for dimensions and geometry checks. Use the two BREPBench reconstructions to cross-check nominal dimensions and understand the feature layout. Semantic PMI is outside the initial BREPBench build.

## Reference reconnaissance

`aetheris inspect --json` reads the reference as one enclosed manifold shell with 483 faces. The supports are 88 planes, 228 cylinders, 116 cones, 22 spheres and 29 tori. The STEP encodes 226 edge curves as B-splines. The shape can use analytic supports while exporting tolerance-qualified intersection curves. [BREPBench case and reference](https://github.com/bmander/brep-bench/blob/main/cases/integration/nist-ctc-04.md).

The supplied isometric looks toward the boss side. In the NIST frame the 30 mm flange spans Z = 0 to +30, and its inset body extends to Z = −40. The red grooved rails and green wedges project farther along −Z. The flange tapers in plan from 500 mm to 350 mm wide along +Y. Most geometry reflects across X = 0. The two dowel holes have independent sites, and the rails repeat along Y with a 200 mm pitch.

The reference feature inspection confirms a Ø10 cross-drill at Y = 402.5 and 602.5 mm, both at Z = −78. At each station the groove interrupts the drill and leaves two coaxial 27.5 mm bores. The wedge bore groups share the inclined axis `(0, −sin(22°), cos(22°))`; the observed diameters are 10.2, 12 and 20 mm. The inspection used an explicit 0.052 mm import tolerance for the reference. The ordinary section command did not close loops at the sampled flange, rail, or wedge stations, so use the support and feature data alongside the STEP and drawings. [NIST drawings](https://pages.nist.gov/CAD-PMI-Testing/models.html).

## Construction sequence

1. **Flange and inset body.** Define the footprint in XY from the straight sides, taper and end stations. Trace exact line and arc spans with R25 corners at the flange. Derive the inset from the same straight supports at a nominal 55 mm setback with its own R13 corners. Keep corner radii in the profiles. Name the flange and platform operations in one `Compose` so later feet and rims have stable owners.
2. **Pockets, slot and bosses.** Use separate pocket recipes or profile families for the +Z pocket pair and the underside hex-pocket pair. Mirror one profile in each pair across X = 0. Derive the open-ended center slot from the center datum. Give the rail and wedge families local construction frames. Each rail uses an 80 × 150 mm rounded footprint and a longitudinal 25 mm groove with an R12.5 roof. The wedge uses a 60 mm-wide, R30-ended footprint and a 22° plane meeting the platform at Y = 225. Its partner shares the slope and reverses the X position. Make one of each before placing the second.
3. **Holes.** Put the 15 perimeter sites on one side in a keyed layout and derive the opposite set. Map both through one countersink recipe (Ø14 shaft, Ø20 sink, 90°). Declare the two dowels independently. Apply the rail's two rows of three drill sites and its cross-drill from the rail setup. Drive the wedge holes from offsets along the sloped face, with plain drills at 0 and 95 mm and counterbores at 30 and 65 mm.
4. **Finishes.** Reference named pockets, rails, wedges and the two stock levels. Check the R5 flange junction and platform rim, R4 rail feet, R5 wedge feet, R5 pocket floors, underside pocket mouth chamfers and R2.5 slot ceiling. A wedge root and its slope must meet on the same boundary. A pocket with equal wall-corner and floor radii can end in a spherical corner directly from the cutter envelope. Preserve that exact geometry when choosing a route.

## Reuse in Firmament

- Use a typed `Feature` recipe for one operation on the owning body. Pocket and hole recipes are the direct fit. CTC-05 already applies one Pocket recipe to a seed and a `Mirrored Profile`.
- Use a typed Record and, where it helps, a `Template Concept Struct` or `Template Profile` for a rail or wedge's reusable setup. The setup can own a footprint, supporting plane and local drill layout. Apply the construction to the common Compose body. A materializing `Template Struct` is a poor fit for these integral features because a specialization creates a part definition.
- Use mirroring and station patterns for placement. Give the recipes explicit descriptors and stable application names so a second setup can change pitch, dimensions or orientation without copying its construction.

## Qualification order

Read back the base stack as one AP242 solid and inspect its two profiles and thicknesses. Add one pocket, one grooved rail and one clipped wedge as separate geometry witnesses before replicating them. The documented feature bounds make a rounded pocket floor, an interrupted cross-drill and the wedge's normal blind counterbore the first operations to qualify. Existing oriented blind-drill routes restrict axes, and the regular blind counterbore currently ends flat. Begin with the semantic hole and reuse the analytic stepped axial construction if the sloped case needs a bounded lowering extension.

When the geometry is complete, grade STEP volume, area, centroid and inertia in the NIST frame, compare the overlay and verify STL closure and orientation. Face splitting may vary with analytic representation. [Firmament reuse](../../../public/reference/language/reuse.md) · [Profiles](../../../public/reference/language/profiles.md) · [Solids and features](../../../public/reference/language/solids-and-features.md).

## First implementation checkpoint

The [Firmament fixture](../../../../fixtures/Regression/Decompile/ctc-04.firmament) derives the flange and platform from one polygon with closed-loop `Inset` and `Round`. The existing line/arc offset and corner solvers supply the geometry. The arrangement also now intersects a line and circle using the perpendicular gap, so an oblique tangent corner stays one junction at this scale. The +Z pockets use one named Pocket recipe and a reflected profile. The existing junction finish handles the R5 platform root.

The fixture builds through the CLI and reimports as one enclosed 77-face AP242 shell with planar, cylindrical and toroidal supports. Its binary STL is watertight, outward oriented and has zero orientation conflicts. A separate R4 rounded rail blank also adds directly to the platform.

The initial pocket floor selector failed with `ComposedBoundaryRebuildUnsupported`. The initial platform bottom rim selector failed with `ProfileRimFinishHistoryUnsupported` because its footprint belongs to an Add operation. The reference confirms five R5 spherical patches at the equal-radius corners of each +Z pocket and one toroidal patch at each reflex corner, all centered at Z = 19.189 mm.

The nearest rail channel syntax, `Groove<Semicircular>` in `Modify Body`, rejects with `compose-modify-feature-unsupported`. The reference channel has straight side walls and a cylindrical roof. Qualify a bounded swept channel from a closed cross-section before adding the interrupted cross-drill. These gaps are recorded in the local CLI witness results.

The Release solution build and full serial test lane passed with 7,282 tests passed and two skipped.

## Named pocket floor and platform rim

The existing `EdgeFinish<Fillet>` with `on: face(Operation.Cap)` and
`target: Boundary` now selects the outer loop of one exposed planar Compose
cap and shares the rolling-ball pass with junction finishes. The exact
equal-radius corner shares one floor contact vertex between its adjacent
cylindrical strips and emits the intervening spherical patch.

The one-pocket witness reimports as a 60-face enclosed solid with five
spheres and one torus. Its STL is watertight and outward-oriented. The
fixture then applies the finish to both pockets and rounds the platform's
bottom rim alongside its original root fillet. That STEP reimports as one
enclosed 117-face shell with 10 spheres and 18 tori. Its STL has zero
orientation conflicts and is watertight and outward-oriented. BREPBench's
STL checker found zero unmatched edges and zero degenerate triangles in both
meshes. All 28 spherical and toroidal supports in the fixture match the
reference centers and radii within 2 × 10⁻⁹ mm. The regression also checks the
STEP-derived mesh using the BREPBench tessellation settings.

BREPBench's normal STEP mass reader measured both outputs as one solid.
Its alternate `by_surface` calculation still rejects an R13 platform wall,
which also occurred on both pre-fillet witnesses.

The Release solution build and full serial test lane passed with 7,284 tests
passed and two skipped.

## First rail, open groove and interrupted cross-drill

The fixture adds the rounded rail as another material level in the same
`Compose`. Its `Groove<BullNose>` uses `ends: Open` on the rail bottom and
traces a straight Concept guide. The cutter opens both end faces and leaves
two straight side walls and an R12.5 cylindrical roof. One `Hole<Shaft>`
from a named construction plane passes through both walls of the rail.
The bounded construction checks the four planar drill crossings and forms
both bores on the same tool axis.

The rail added split points on the long pocket edges. The rolling-ball pass
now shares a section where two selected collinear edges have the same two
planar supports. Tangent strip junctions against a plane solve the offset
equation directly, keeping their straight contact rails collinear through STL
triangulation.

CLI validation admits the fixture. STEP reimport reports one enclosed
146-face shell and recognizes two Ø10, 27.5 mm-deep bores at Y = 402.5 and
Z = −78. The R5 pocket floors and platform finishes remain in the imported
body. The BREPBench mass reader measures the groove and drill volume deltas
as 130,565.538909 mm³ and 4,319.689899 mm³, matching the analytic cutter
volumes within 0.000001 mm³. Its alternate `by_surface` calculation still
rejects the earlier R13 platform wall. The 19,452-triangle binary STL is
watertight and outward-oriented, and BREPBench's STL checker reports zero
unmatched edges and zero degenerate triangles. This stage qualifies the first
rail and one cross-drill of the reconstruction.

The Release solution build and full serial test lane passed with 7,285 tests
passed and two skipped.

## Second rail

`RailBlank` owns the footprint for both rail stations. The second profile
specializes the first with `with`. The guides and drill centers use the
same 200 mm pitch, and both drills use one entry plane. Compose now binds
layout points through the scalar expression evaluator. Open grooves resolve
their named caps before cutting. Each drill must cross two walls belonging
to one channel.

STEP reimports as one enclosed 167-face shell, with two Ø10 bores of
27.5 mm depth at each of Y = 402.5 and 602.5 mm. The 22,476-triangle STL
is watertight and outward-oriented. BREPBench reports zero unmatched edges
and zero degenerate triangles. Its STEP volume increased by
464,428.045315 mm³, matching the analytic volume of the added rail with
its channel and cross-drill. A local pitch check at 210 mm moved the
second bore pair to Y = 612.5 mm and preserved mesh closure.

The full Release lane passed with 7,285 tests passed and two skipped.

## Source inspection and the R13 trim

Source `inspect` shares the feature-route selection used by `validate`.
When a construction requires build admission, inspection uses the compiled
document and materialization receipts to list the grooves, drills and
finishes. Build rejection diagnostics surface through the same path.

The earlier R13 `by_surface` result is an alternate orientation diagnostic.
BREPBench's standard reader follows each face's `same_sense` and measures the
two-rail output as one 167-face solid. The alternate reading follows each
support surface's normal when orienting its loops. Flipping only the R13
face's `same_sense` in a diagnostic copy makes the standard reader reject
that face. The original trim and face sense are correct.

The rebuilt STEP matched the two-rail checkpoint byte for byte. The full
Release lane passed with 7,286 tests passed and two skipped. The final CLI
build also passed all 779 CLI tests.

## Inclined wedges

The footprint has a 60 mm width, a semicircular R30 nose centered at
`(95, 105)`, and a straight landing at Y = 225. The inclined plane cuts
the nose cylinder with an exact ellipse and meets `InsetPlatform.Bottom`
at the landing. A mirrored profile makes the second wedge about X = 0.
Both Adds share one 22° construction plane.

The single-wedge checkpoint reimports as one enclosed 171-face STEP shell.
The mirrored checkpoint reimports as one enclosed 175-face shell with two
elliptical trims. Both STLs are watertight and outward-oriented. BREPBench
found zero unmatched edges and zero degenerate triangles. The measured
volume increment for each wedge is 250,353.236065 mm³, matching the integral
of the projected footprint's depth. The mirrored build restores the centroid
to X = 0.

The analytic nose reaches Z = −100.603934 mm. The default STL samples it
within 0.018 mm. The CLI's vertex-based bounding box misses the minimum
in the interior of the ellipse.

The nominal plain holes are Ø10.2 with a 30 mm cylindrical depth and a 118°
point. The stepped holes are Ø12 with a 40 mm cylindrical depth, a Ø20
counterbore 20 mm deep, and the same point. A witness using
`Hole<Shaft>`, `from: WedgeCut` and `end: ShaftDepth(30mm)` reached the
clearance planner, which rejected the 22° axis. A blind
`Hole<Counterbore>` witness was rejected during construction-plane hole
binding. The plain holes can retain their syntax with a bounded
inclined-face clearance route. The counterbores need that route and admission
of the blind end and counterbore dimensions together.
Three nominal drill tips end above the wedge seat at Z = −40 mm. The
clearance proof therefore needs the connected wedge and platform material.

The full Release lane passed with 7,286 tests passed and two skipped.

## Wedge drills

The two Adds reuse one R30 footprint and its mirror. Two keyed station
sets and two hole recipes drive the four holes on each wedge from the same
22° entry datum. The inclined shaft and counterbore syntax uses the existing
`Hole` declarations. The datum's origin and normal use shared static dimensions.

The drill planner checks the exposed body after the wedge Adds. It proves
clearance for each depth span with a conservative bounding box and exact
support and trim bounds. This allows a tool to cross the buried wedge seat
while refusing openings that reach an exposed boundary. It emits analytic
cylinders and cones with planar counterbore shoulders.

STEP reimport finds one enclosed shell with 219 faces. The regression
checks the eight openings, transition rings, and 118° drill points. The
BREPBench mass reader measures a volume reduction of 44,863.579468 mm³ from
the two-wedge checkpoint, matching the analytic tool volume within 0.000001 mm³.
The 33,152-triangle STL is watertight and outward-oriented. BREPBench finds
zero unmatched edges and zero degenerate triangles. The whole-part volume
remains 4.61% above the NIST reference during this reconstruction stage.
A local edit moved the near counterbore station by 1 mm. Both instances
moved together, preserving total volume and the X centroid. The measured
change in Y centroid matched the analytic prediction.

The full Release lane passed with 7,287 tests passed and two skipped.

## Mirrored underside pockets

One rounded six-sided profile and its mirror drive two instances of
`MillSidePocket`. `Pocket` now binds a finite cut from `InsetPlatform.Bottom`
and exposes the downward-facing floor through the existing `.Floor` selector.
The footprint and floor finish share the same 5 mm cutter radius.

Both pockets are 26.25 mm deep, with floors at Z = −13.75 mm. The twelve R5
spherical corner centers match the NIST STEP. The 277-face STEP reimports
as one enclosed solid. The pocket pair removed 432,120.449464 mm³, matching
the analytic integral within 0.000001 mm³. The 42,956-triangle STL is
watertight and outward-oriented. BREPBench found zero unmatched edges and
zero degenerate triangles. The model's volume is now 2.14% above the reference.

The 5 mm mouth chamfers are part of the edge-finish pass. A witness using
`EdgeFinish<Chamfer>` on `face(RightSideRecess.Mouth)` returned
`ComposedBoundaryRebuildUnsupported`. That path rebuilds a single-stock rim.
The remaining finish needs to address an inner loop on the platform cap and
retain the pocket walls and floor blends. In the reference the lip spans
Z = −40 to −35 mm and the corner radius grows from 5 to 10 mm at the mouth.

The full Release lane finished with 7,287 passing tests and two skips.

## Side-pocket mouth chamfers

`EdgeFinish<Chamfer>` selects a named pocket's inner rim with
`on: face(Pocket.Mouth)` and `target: Boundary`. Both mirrored applications
share a 5 mm distance. The finisher matches the pocket profile to the exposed
entry loop, shortens its wall rails, and shares the expanded mouth and throat
edges with exact planar and conical chamfer faces. The clearance proof
checks the wider opening against adjacent boundaries, including an oblique
platform fillet cylinder. The floor rounds and other body operations remain
part of the same solid.

The single-chamfer witness reimports as a 289-face shell with a watertight
STL. The mirrored pair reimports as one enclosed shell with 301 faces and
keeps the twelve R5 floor-corner spheres. The twelve new cones have the
reference's 45° half-angle and exact axes, with radii of 5 mm at Z = −35 mm
and 10 mm at Z = −40 mm. The local BREPBench STEP mass reader measures
9,437.351613 mm³ removed across both pockets, matching the analytic band
volume within 0.000001 mm³. The 45,672-triangle STL is outward-oriented and
has zero orientation conflicts, unmatched edges, and degenerate triangles.
The whole-part volume is 2.09% above the reference.

The regression also rejects a 22 mm chamfer whose wall trim reaches the floor
blend. A separate top-entry witness builds and meshes using the same selector
with a chamfer as its only edge finish.

The full Release lane finished with 7,288 passing tests and two skips.

## Rail roots, wedge roots, and slot roof

Both R4 rail roots use `where: RailStock meets InsetPlatform`. The clipped
wedges use the same junction syntax with R5. The inclined face ends each
wedge's two side strips in exact elliptical trims and retains the sharp
landing at Y = 225 mm. The toroidal nose strip meets the side strips
tangentially. The inclined drill clearance proof checks whether its whole
envelope stays inside the new torus's inner radius.

The front slot is a `Slot2` profile removed from the platform underside.
Its ceiling is at Z = −14.875 mm. The R2.5 roof blend selects the walls
from the tool profile, and the platform bottom rim selects walls from the
platform profile. This leaves the slot entry open and trims both rounds
to the faces they meet. The rounding input merges harmless section-level
splits in cylindrical pocket walls, so the extra slot ceiling level does
not shorten the usable wall at the adjacent R5 pocket floors.

The rail pair adds 3,150.331543 mm³, the wedge pair adds 3,564.835709 mm³,
and the rounded front slot removes 212,330.290912 mm³. The local STEP mass
checks match all three analytic volume changes within 0.000001 mm³. STEP
reimports as one enclosed 307-face solid. The 47,438-triangle STL is
watertight and outward-oriented, with zero orientation conflicts, unmatched
edges, and degenerate triangles. The reconstruction is 0.91% above the
reference volume, with the perimeter countersinks, dowel holes, and rail
drill patterns still pending.

The full Release lane finished with 7,288 passing tests and two skips.

## Perimeter and underside drilling

Five local `Line2` guides share the flange dimensions and drive the keyed
bolt stations. Each `Along` block evaluates distances from its guide's start
during compilation. Both sides reuse those stations. Four patterns reuse
one row along the rail with X reflection and the existing rail pitch. The
two dowels have independent reference offsets. Compose evaluates the
transformed hole centers as typed Length expressions.

The plate adds 30 Ø14 through holes with Ø20 by 90° countersinks, two
Ø12.1 underside dowels, and twelve Ø6.65 rail drills. The underside
drills reuse the planar clearance check and 118° drill-point geometry.
The volume removed is 159,755.697964 mm³, within 0.000001 mm³ of the
analytic tool volume. STEP reimports as one enclosed 543-face solid.
The volume is 0.022556 mm³ above the reference and the area is
0.000872 mm² above it.

The drilled flange needs a planar triangulation fallback for many holes.
The fallback removes numerically collinear samples from the seed rings,
then restores the shared boundary samples before merging cells. The
100,726-triangle STL is watertight and outward-oriented, with zero
orientation conflicts, unmatched edges, or degenerate triangles. Local
BREPBench STEP and mesh grading both pass. The STL likeness to the
published reference mesh is 0.9998.

The full Release lane finished with 7,289 passing tests and two skips.
