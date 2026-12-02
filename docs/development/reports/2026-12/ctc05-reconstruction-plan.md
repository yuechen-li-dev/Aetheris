# CTC-05 reconstruction plan

Build one editable Firmament part. Use the flange underside as Z = 0, the
main shaft as the +Z axis, and X = 0 (YZ) as the mirror plane. The bridge
runs along X. The upper block leans toward +Y, so a half-turn about Z would
move its front to the wrong side. Apply the engraving to the +X face after
the symmetric construction.

## Reference

Use NIST's AP242 model `nist_ctc_05_asme1_ap242-e1.stp` in the repository
STEP corpus. SHA-256 is
`59bbc09a34621c03106e4c1b2a5bc909fdb67463117c16c4965ee7a6fe5c1521`.
The CLI reports one enclosed manifold shell, 156 faces, and bounds of
X ±263.525 mm, Y ±279.4 mm and Z 0–482.6 mm. The Rust reconstructions
`nist_ctc_05.rs` and `nist_ctc_05 (1).rs` agree on the main profiles and
drilling schedule. Their feature order and intermediate solids describe
their respective kernels. Dimensions below follow the reference in inches.
Convert them exactly to millimetres when authoring Firmament.

[NIST CTC-05 drawing](https://www.nist.gov/system/files/documents/noindex/2022/04/06/nist_ctc_05_asme1_rd.pdf) · [NIST CAD and STEP sources](https://www.nist.gov/ctl/smart-connected-systems-division/smart-connected-manufacturing-systems-group/mbe-pmi-0)

## Build order

1. **Start with the bottom-up stack.** Trace the flange outline from an R11
   circle and its two flats at X = ±10.375. Compose it from Z = 0 to 1,
   then add the R6 hub. Its cylindrical wall stops at Z = 4.75 and its
   45° chamfer reaches R5.75 at Z = 5. Model the underside as a flat-bottom
   bore at R5 through Z = 4, with a 0.375 × 45° lead-in at the mouth. Use
   the cone/frustum sections for the chamfers. First build and reimport this
   stack, then compare its axis section against the reference.
2. **Add the bridge and upper block.** Use an analytic R8 cross-cylinder
   along X at Y = 0, Z = −5.75, bounded to a 5.5-wide bridge and the
   flange flats. Its crown is milled flat at Z = 2.15. On the hub, build
   the block from Z = 5 to 11. Its front leans 12.5° from vertical through
   Y = −3.33 at Z = 5. The wings are 2 thick normal to the leaning planes
   and reach X = ±3.5. The middle ends at X = ±2.5 and the rear arc is
   R5 about (X = 0, Y = −2). Use the actual planes and cylinder to define
   the changing cross sections. Add the R1.25 shaft from Z = 11 to 19,
   with a 0.25 × 45° tip chamfer.
3. **Author side detail from one side.** Trace one open-ended 1.5-wide
   bridge slot with its semicircular end at X = 8 and its floor at Z = 1.8.
   The slot opens through the outer flat. Mirror it across YZ. Use the same
   mirror plane for the wing details and drilling layouts. Qualify one
   open-ended slot on the crowned bridge before expanding the pair.
4. **Add semantic holes.** The ten flange holes have Ø0.75 shafts and
   Ø1.5 counterbores from Z = 1 to 0.5. Use a keyed set on the nominal
   R8.75 bolt circle and omit the two sites on the bridge axis. The STEP
   puts four sites at (±4.374518945, ±7.578). This is about 0.014 mm
   from the ideal 30° positions. Carry the STEP sites in the benchmark
   reconstruction. On each slot floor, two Ø0.3125 drills at |X| = 8
   and 9.25 run from Z = 1.8 to a shaft shoulder at Z = 0.6. Each wing
   has three Ø0.4219 drills from |X| = 3.5 to shaft shoulders at
   |X| = 2.3. The heights are Z = 6.75, 8.125 and 9.5, with corresponding
   Y positions −1.917754826, −1.612924665 and −1.308094504. These positions
   follow the leaning wing midplane. All ten blind drills have 118°
   included tips beyond the shaft shoulders. Use bounded drill features
   and validate a single seed for each orientation before mirroring.
5. **Finish the junctions.** Apply R0.25 rounds at the shaft and block
   roots and around the hub, bridge and flange junction. Qualify the
   analytic planar, cylindrical, toroidal and spherical pieces first.
   The hub-to-crown intersection has four rational blend supports in
   the reference. Both Rust versions use special join or trimming work
   for this transition. Reduce one quadrant to a separate witness for
   the rolling-ball law and trim intersections, then carry the mirrored
   result into the assembled finish. Compare any native approximation
   against the reference before choosing its export representation.
6. **Engrave last.** The STEP has two recessed outline regions on the +X
   face at X = 2.5, with floors at X = 2.42. Both Rust outline arrays
   have two entries. Use the actual outline as an externally supplied
   SVG path asset, with a pinned digest, a defined local frame and an
   explicit scale. Feed closed profiles and their counters into the
   maker's-mark engraving pipeline. The existing HexBolt route produces
   profiles from font text, expects a circular cap, and limits depth to
   0.3 mm. CTC-05 requires a general planar-face engraving route and
   its 0.08 in (2.032 mm) depth. Qualify the path and pocket on a plain
   planar witness first.

## Verification

This reconstruction targets the BREPBench geometry checks: a single manifold
solid on STEP reimport, volume, area, centroid, inertia and mesh agreement.
Semantic PMI belongs to a later Aetheris fixture. Use the pinned original STEP
and the previously qualified 0.022 mm reference trim allowance when exact
boundary evidence requires it. [Reference trim qualification](ctc-boundary-recovery.md)

## Crowned lower stack

The lower portion of the [Firmament fixture](../../../../fixtures/Regression/Decompile/ctc-05-turned-stack.firmament)
contains the clipped flange, turned hub, blind underside bore, ten counterbores
and crowned bridge. The 45° hub bevel and bore entry use the existing exact
Compose draft construction with its angle limit extended to include ±45°.

The separate shaft probe composes an analytic cylinder and tip frustum at
their final Z stations, 279.4–482.6 mm. Its STEP reimports as one enclosed
solid and exports a watertight STL with zero orientation conflicts.

The bridge uses a rectangular XY `Add` with `roof: BridgeCrown` pointing to a
YZ trace. The section stack arranges the shoulder footprint against the hub.
At plan time it cuts the exposed footprint into three bands, then lifts the
band boundaries to the two cylindrical shoulders and the milled plane. Each
lifted edge is shared with its adjacent wall. The completed plan materializes
once.

The crown-to-hub trim in inches is the curve
`(±sqrt(36−y²), y, −5.75+sqrt(64−y²))` over
`sqrt(64−7.9²) ≤ |y| ≤ 2.75`. It meets the hub's horizontal crown-plane
trim at the inner endpoint and the bridge side plane at the outer endpoint.
Four bounded non-rational trim curves and their face-local traces carry the
join in STEP. The reimport has one qualified solid with 199 faces and no
missing pcurves. Its boundary-integral volume of 9,029,378.794759 mm³ agrees
with independent section integration within 0.02 mm³. The qualifier reports
up to 8.87 × 10⁻⁶ mm on eight recovered arc edges. The standalone bridge
reported the same maximum. The reimported STEP exports a watertight
STL with zero orientation conflicts. CLI reports for the checkpoints are
under `artifacts/local/ctc05-reconstruction-notes/`.

## Four-layer stack

`BlockLayout` owns two `Polygon2` guides for the XY stations at Z = 127 and
279.4 mm. Each trace uses the polygon's straight edges and the shared rear
arc in place of its rear chord. Both use ±X stations for the wings. The three
leaning faces follow 12.5° parallel planes. The wing depth is 50.8 mm normal
to those planes. The rear is a vertical R127 mm cylinder centered at
Y = −50.8 mm. `Add Block` links the stations using `topProfile:`. The
section-stack planner builds the exact planes and cylinder and resolves their
contacts with the hub seat and shaft. The shaft and its 45° tip chamfer are
the last two spans of the same Compose.

The STEP reimports as one qualified solid with 217 faces at the full reference
bounds, including a height of 482.6 mm. The volume is 12,750,270.513 mm³ and
agrees with independent section integration within 0.02 mm³. The STL is
watertight with 58,842 triangles and zero orientation conflicts. The
`Polygon2` version exports byte-identical STEP and STL to the initial
point-and-line authoring. See `four-layer-polygon-compound.json` and
`four-layer-polygon-mesh.json` in the local artifact directory above.

## Bridge machining

`BridgeRecess` is a `Pocket` recipe on `Bridge.Top`. The +X profile is a
`Slot2` that extends beyond the flange flat so the outer end opens through
the side. `Mirrored Profile` reflects it across the YZ datum. Both cuts are
38.1 mm wide, with R19.05 mm inside ends and a floor at Z = 45.72 mm. Two
Ø7.9375 mm blind drills enter each floor. The +X centers are X = 203.2 and
234.95 mm. Mirrored features cut the −X side. The 30.48 mm shaft depth ends
at Z = 15.24 mm and each drill ends in a 118° point.

The roof planner arranges the cuts at their real Z levels in the flat band
and places the neighboring wall seams on the cylindrical bands. The axial
drill planner proves the tool corridors, attaches the four cavities to the
plan, and the finished body materializes once.

The STEP reimports as one qualified 253-face solid with two drilled floors,
no missing pcurves, and no face-orientation disagreements. Its volume is
12,693,079.535793 mm³, which agrees with the independently evaluated removal
within 0.02 mm³. The STL is watertight with 69,274 triangles and zero
orientation conflicts. The qualifier reports up to 8.87 × 10⁻⁶ mm on 16
recovered edges. See `bridge-machined-compound.json` and
`bridge-machined-mesh.json` in the local artifact directory above.

Upper wing drills, junction rounds, and SVG engraving remain open. Full-part
BREPBench parity is still pending.
