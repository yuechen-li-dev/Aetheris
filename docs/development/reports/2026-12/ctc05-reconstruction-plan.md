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

## Shaft foot and crossed-cylinder blend experiment

`ShaftFoot` rounds the closed `Shaft meets Block` rim at R6.35 mm. Junction
operands now survive syntax expansion, and the varying stack selects the rim
from its Compose face ownership. A local splice replaces the floor and shaft
rims with concentric circular trims on one toroidal support. The four sectors
follow the existing shaft seams. The reimport has one qualified solid and
257 faces with no orientation disagreements, repairs, or missing pcurves.
STL is watertight with zero orientation conflicts. The fixture checks the
torus radii, axial station, and analytic volume increment.

In the crossed-cylinder experiment the ball center runs on both supporting
cylinders offset by R6.35 mm. A sampled polynomial fit spans the angular fan
between the two contact directions. JudgmentEngine evaluated five bounded
control nets, rejecting candidates outside the sampled position, rail and
normal budgets before scoring by control count. It selected degree 7 × 10
with 88 controls. On a 241 × 241 grid the measured deviation from the ideal
roll was 0.000000483 mm, and the sampled maximum contact radius and normal
deviations were 0.000000434 mm and 0.0000135°. The kernel evaluated the
selected nonrational net at independent witness parameters. The standalone
experiment and net live under `artifacts/local/ctc05-reconstruction-notes/`.
A single exact rolling torus requires a planar circle of ball centers. A
least-squares plane through 501 centers over the same guide interval had a
maximum sampled residual of 0.0180 mm.

Independently fitting the four archived rational supports yielded a sampled
gap under 0.000020 mm at degree 6 × 8. The source supports depart from the
nominal rolling-ball law by up to 0.01677 mm across their untrimmed domains.
The end-trim probe found two roots at some stations on the full flat torus or
upright cylinder. Clipping to the flat torus kept one root throughout the
sample. The upright-cylinder root left its physical sector near the crown
contact. The later five-boundary probe identifies the continuation.
The support experiment does not establish the closed body's BREPBench accuracy.

A reduced hub seat and inclined block isolate the block-foot corner failure.
`UniformRounding` selects all eight concave footprint edges at Z = 127 mm
and refuses at the first inclined corner. `uniform-rounding-vertex-unsupported`
identifies the kept edge and the two filleted edges whose mitre requires an
oblique corner construction. The reduced probe omits the crown and its spline
trims. See `block-foot-fillet-result.json` in the local artifact directory.
The R6.35 mm strip on the leaning front meets its wall at Z = 131.9756 mm.
The upright and leaning back strips meet their walls at Z = 133.35 mm and
134.7244 mm. An exact trim plan must therefore cover cylinder-to-plane runs
between tangency stations as well as cylinder-to-cylinder runs below them.

BREPBench's STEP classifier accepts the shaft-foot stage as one advanced
B-rep. Its mass tool reports a relative volume error of 1.59 × 10⁻⁶ and a
relative area error of 1.48 × 10⁻³ against the case tolerance of 4 × 10⁻⁶.
It also reports an empty-region error on a bore lead-in cone face. The
pre-fillet stage and `bore-lead-in-probe.firmament` reproduce that cone
diagnostic. The reduced part's aggregate volume and area agree with the
closed-form cylinder and frustum calculations within 3 × 10⁻⁸ mm³ and
2 × 10⁻¹⁰ mm². At this checkpoint the block-foot and lower junction rounds,
wing drilling, and engraving were still open.

## Wing drilling

`WingDrillLayout.Sites` generates three points at 34.925 mm vertical pitch
along the wing midline. The two patterns use that same layout on the opposing
planes swept by the named `BlockFoot` edges. The second recipe reflects the
local horizontal coordinate so the inward facing planes stay right-handed.
Every cavity has a Ø10.71626 mm shaft, 30.48 mm full-diameter depth and a
118° point.

The transverse clearance planner evaluates the section at the start of the
tool's clipped height span and bounds the moving planar walls throughout that
span. The reduced breakout case shifts the wing pattern by 22 mm toward a
leaning wall and fails the corridor proof. STEP reimport finds all six shafts
and cones at their reflected positions in one 269-face solid. The six STEP
mouth centers and tip apices agree with the reference to within 10⁻⁹ mm. The
STL has 76,742 triangles and zero unmatched or orientation-conflict edges.

BREPBench measured 866,214.145353 mm² and 12,677,807.520780 mm³. The six
drills added 6,247.036430 mm² and removed 17,075.385535 mm³ relative to the
shaft-foot stage, which agrees with independent cylindrical and conical area
and volume calculations. The part is now 4,971.824892 mm² above reference
area and 17,095.616129 mm³ below reference volume. The bore-cone per-surface
diagnostic still reproduces. BREPBench mesh likeness rose from 0.9968 to
0.9982. The next checkpoint added the block-foot round.

## Constant-radius block foot

`BlockFootRound` uses `where: Block meets HubLead` at R6.35 mm, with the
existing `EdgeFinish<Fillet>` form. The splice builds seven cylindrical
strips and one torus with a 133.35 mm major radius and 6.35 mm minor
radius. It also retains the shaft-foot fillet. The eight block-foot supports
match the axes and radii in the reference STEP within 10⁻⁹ mm, and all 22
trim vertices agree within the same bound.

The floor and tangent rails are planar lines or circles. Oblique corners
use an exact cylinder–cylinder ellipse up to the first tangency station and
an exact cylinder–plane ellipse up to the second. Two rear trims follow
the intersection of a cylinder and the torus. Their nonrational cubic
B-splines have a Hermite remainder bound below 0.00000025 mm. The same
edge is used on both supports through each trim. The planner checks the
trim branches, strip clearance, and the circular seat before export.
Across 4,001 samples per rear trim, the rebuilt curves deviate from the
analytic supports by at most 0.000000090 mm. The corresponding reference
curves deviate by up to 0.000234 mm on the same supports.

STEP reimport qualifies one 277-face solid with no repairs or missing
pcurves. The shared UV tessellator now handles the bounded torus chart.
STL is watertight and consistently oriented. BREPBench measured a volume
increase of 5,332.7668 mm³, which agrees with an independent section integral
of 5,332.7668 mm³, and an area reduction of 1,637.3179 mm². Mesh likeness
rose from 0.9982 to 0.9986. Area is still 3,334.51 mm² above the reference
and volume is 11,762.85 mm³ below it at this checkpoint.

## SVG maker mark

`MakerMark NistLogo` cuts the two outlines on the +X face at X = 63.5 mm.
The 2.032 mm recess ends at X = 61.468 mm. The sibling SVG reproduces
the straight and circular edges of NIST's AP242 floor faces `#1453` and
`#1466`. Its hash pins the UTF-8 content with canonical LF line endings.
The file encodes millimetres from Y = 31.75 mm and Z = 266.7 mm, with SVG Y
increasing downward. The asset was extracted by reading the STEP faces'
oriented edge loops and resolving each line or circle into SVG path commands.
Build it with `aetheris build fixtures/Regression/Decompile/ctc-05-turned-stack.firmament`.

The feature adds blind contour pockets to the existing planar face after
junction finishing. The corridor proof checks the mouth against its planar
trim and separates the complete depth from all other faces. The original
loops and unrelated face IDs are retained. CLI validation, STEP reimport,
and STL export pass. The STEP contains one qualified 311-face solid with no
repairs or missing pcurves. STL has 86,422 triangles and no orientation
conflicts.

BREPBench measured 905.360015 mm³ removed and 601.378120 mm² added, matching
the independent area and perimeter integrals of the reference outlines.
Mesh likeness is 0.9986. The area is 3,935.885 mm² above the reference and
volume is 12,668.209 mm³ below it with the lower blend network absent.

## Lower blend isolation

Rounding the flange-foot edges alone on a reduced flat bridge fails where
the toroidal and cylindrical strips meet an unrounded upright edge. Including
the upright strips moves the refusal to the mixed corner at the bridge roof.
Giving the reduced hub and bridge a common planar ceiling isolates and closes
the bottom network with the existing uniform-rounding route. It reimports
as one 28-face solid with four spherical corner patches and two toroidal
strips. The four sphere centers agree with the reference within 4 × 10⁻¹³ mm
and their radii agree exactly. The reduced OBJ mesh is watertight. Binary STL
validation finds nine triangles on planar face 4 that become collinear at
float32 precision.
The full host's uniform-rounding route refuses its
existing block-foot torus before it offers lower edges for selection.

The NIST reference uses five edges per crossed-cylinder patch. The side
trim follows the upright fillet cylinder through the first 0.76982353 of
the rolling arc, then continues on the bridge side plane. The three surfaces
meet at (139.26637247, 69.85, 45.12271740) mm in the +X,+Y quadrant. The
nominal rolling geometry recovers all five reference vertices in all four
quadrants within 4 × 10⁻¹³ mm. Polynomial trims paired with the 7 × 10
polynomial support have at most 0.00000043 mm sampled lift mismatch over
the three end boundaries. See `lower-crown-five-boundary-probe.json` and
`lower-crown-trim-fit.json` in the local artifact directory.

## Complete lower junction

The fixture declares the three adjoining 6.35 mm junction fillets with
`EdgeFinish<Fillet>`. The bounded route obtains the flange, centered bridge,
and round hub dimensions from Compose. It applies one local patch network
after the upper foot fillets and before the SVG engraving. Four cylinders
round the bridge feet, two tori round the hub foot, and four spheres join the
feet to the upright rounds. Two tori round the milled roof. Four non-rational
spline patches follow the rolling ball where the crossing cylindrical walls
meet. Each has five shared trim edges.

A 0.8-scale source witness without engraving produces one solid and 0.512
times the full-scale volume with the same junction declarations. The polar
frame on each corner sphere puts its trims on the equator and meridians.
STEP reimport reports the same tolerant-edge disclosures as on the sharp
engraved model.

The STL path tessellates the canal patches in their stored trim charts, reusing
edge samples from their neighbors. The adjacent hub panels subdivide the curved
interior in their cylinder charts. The final binary STL has 176,662 triangles,
zero degenerate triangles and zero unmatched edges. It passes the BREPBench
mesh grader with likeness 0.9996.

The local BREPBench STEP grader passes the 305-face AP242 solid. Relative errors
against the pinned reference are 4.81 × 10⁻⁷ for volume, 6.68 × 10⁻⁷ for area,
6.42 × 10⁻⁷ for centroid, and 1.62 × 10⁻⁶ for inertia. The case tolerance is
4 × 10⁻⁶. The 6.35 mm rounds add 12,674.317 mm³ and remove 3,935.310 mm²
from the engraved sharp model. The optional per-surface diagnostic still
reports the bore cone chart refusal observed in the sharp model.

The full Release test lane passed with 7,253 tests and 2 skips.

## Fine STL qualification

At the BREPBench STL settings of 0.002 mm chord tolerance and 2° normal
tolerance, the original torus chart hit the triangle budget. Its initial
triangulation joined distant points on the boundary and refinement repeatedly
bisected those diagonals. The cylinder trim charts had the same failure at
that resolution.

The trim mesher now distributes a coarse staggered lattice in tolerance-scaled
surface coordinates before refinement. An edge flip can improve the smaller
of the two triangles' minimum angles while the shared trim edges retain their
samples. The torus layout scales both angular directions independently.
Cylinders use only a few rows along their straight generators. The existing
chord, angle, and refinement limits still govern the final triangles. A seeded
chart that cannot meet them retries the boundary-only layout at the same
tolerances. This retains the tangent tee's cylindrical chart. Triangle lowering
indexes the vertices once and evaluates each patch normal once per vertex.
Connectivity is checked as triangles arrive during validation.

CTC-05 passes the BREPBench mesh grader with 1,066,382 triangles at the fine
settings. The original failing torus uses 10,933 triangles. The default CLI
STL also passes and uses 81,580 triangles, down from 176,662. Both meshes
are closed and consistently outward oriented. The regression covers both
the default and fine policies.

The unmodified BREPBench runner, rebuilt with the mesher changes under Linux
NativeAOT, writes the fine STL in 56.4 s. The grader found zero degenerate
triangles and unmatched edges in the binary output. The runner's STEP output
is byte-identical to the previous export.

The full serial Windows Release lane passed 7,245 tests with nine skips.
This included the assembly USD test, which had reached its 5 s display
tessellation timeout in the parallel run.
