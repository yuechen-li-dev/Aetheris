# Grooves and manual ribs

Use named Concept guides or Paths to locate a channel or reinforcing rib. The
guide retains layout intent; the feature supplies its section and dimensions.
Both features produce one integrated analytic body, rather than overlapping
tool solids.

## Manual rib

This complete example is
[manual-rib.firmament](../../../fixtures/Canonical/Features/PathFeatures/manual-rib.firmament):

```firmament
Model ManuallyRibbedPlate {
    units: mm
    Concept Struct Layout on XY {
        Point2 Start { position: [-18mm, 0mm] }
        Point2 End { position: [18mm, 0mm] }
        Line2 Spine { from: Start; to: End }
    }
    Box Plate { size: [60mm, 40mm, 6mm] }
    Modify Plate {
        Rib<Rectangular> Stiffener {
            on: face(Plate.Top)
            path: Layout.Spine
            thickness: 3mm
            height: 10mm
            draft: 2deg
            ends: Round
        }
    }
}
```

`Rib` adds material to an existing host. It does not run AutoRib, relocate a guide,
or select a reinforcement network.

- `path` names a line, circular arc, circle, or a Path resolving to one such
  segment. Guide coordinates are XY coordinates local to the support.
- `thickness` is the full base thickness, centered on the guide.
- `height` is measured outward from the support.
- `draft` defaults to `0deg`. Positive draft narrows both sides toward the top:
  top thickness = base thickness − 2 × height × tan(draft).
- `ends` defaults to `Flat`. Straight guides also admit `Round`, giving
  semicircular ends in plan. Flat end planes remain at the guide endpoints:
  side draft does not shorten the guide. Flat end faces therefore have zero
  end draft, even when the band sides have positive draft.
- A closed circular guide has no ends; omit the field.

For a rounded straight rib, the guide endpoints are the centers of its rounded
ends. Overall length is guide length plus thickness at the relevant height.
An [arc rib](../../../fixtures/Canonical/Features/PathFeatures/arc-rib.firmament)
uses exact conical sides when drafted.

## Rib junctions and mixed features

Separate named ribs may meet as T, L or X junctions. Their footprints are
united into one material boundary; internal overlapping walls are removed.
Zero-draft line, arc and circular ribs may have different heights. Drafted
junctions currently require straight Flat-ended ribs of one common height.
The compiler proves the boundary stays affine through every possible section
event; topology-changing taper rejects rather than emitting an approximate loft.

The complete [reinforced mounting plate](../../../fixtures/Canonical/Features/PathFeatures/reinforced-mounting-plate.firmament)
combines two crossing drafted ribs, counterbored and countersunk through holes,
and a top perimeter fillet. Top-entry `ThroughAll` holes and one `+Z` perimeter
Fillet or Chamfer reuse the ordinary stock feature builders. Rib and groove
footprints must clear the holes' largest entry diameter and the perimeter finish.
The holes do not require a perimeter finish. Noninteracting grooves may share the same stock. A hole crossing a rib, or a
groove crossing another path feature, is explicitly rejected.

Build JSON exposes `ribPlanning`: the selected construction, candidate admission
and utility, and checked section intervals. Existing isolated constructions are
preferred to preserve their geometry. A completely buried/redundant named rib
is rejected because no independent feature boundary survives. Feature order does
not change a junction network's generated geometry or semantic names.

## Plate channels and circular face grooves

[plate-channels.firmament](../../../fixtures/Canonical/Features/PathFeatures/plate-channels.firmament)
contains two separate straight channels. Inside `Modify Plate`, write:

```firmament
Groove<Rectangular> Channel {
    on: +Z
    path: Upper
    width: 4mm
    depth: 2mm
    ends: Round
}
```

`Groove<Rectangular>` removes a centered band of the specified width and depth.
`Groove<Semicircular>` takes `radius` instead: opening width is twice the radius
and depth equals the radius. Supplying independent width/depth to a semicircle
is rejected.

For Round-ended straight channels, guide endpoints are cap centers: the opening
extends by half its width beyond each end.

A straight semicircular channel has a cylindrical bottom and, with Round ends,
spherical end patches. A circular or arc channel has a toroidal bottom.
[plate-seal-groove.firmament](../../../fixtures/Canonical/Features/PathFeatures/plate-seal-groove.firmament)
demonstrates a circular face groove.

### Closed rectangular channels

On a Box top, a rectangular groove can follow a closed line-and-arc Path or a
named Profile loop such as `Centerline.Outer`. The
[flat-end cross groove](../../../fixtures/Canonical/Features/PathFeatures/flat-end-cross-groove.firmament)
traces two `Rect2` guides and rounds their turns. The resulting curve is the
centerline of a 6 mm wide, 9 mm deep channel. The compiler derives both walls
from that curve, and the island inside the channel remains part of the plate.

The centerline must be tangent through every join, including closure. Both
offsets must remain simple, disjoint and enclosed by the stock. The depth must
leave a positive floor. Omit `ends` for a closed path. A through hole on the
retained island needs a distinct support plan and currently rejects.

On a Compose, the same groove goes into the flat top or bottom of a Base or an Add, which may have draft:

```firmament
Groove<Rectangular> Seal { on: face(Ring.Bottom); path: SealPath.Outer; width: 8mm; depth: 8mm }
```

Here the path is a loop of a Profile. Draw it on the groove's middle line. The groove is cut after the edge finishes. It has to
clear every edge of its face, and openings inside the ring stay with the island.

### Bull-nose channels

`Groove<BullNose>` can follow a closed chain of tangent circular arcs on a Box
top. Its `width` and `depth` describe the full opening and deepest cut.
`cornerRadius` rounds both floor edges, leaving a floor of width
`width - 2 * cornerRadius` and straight wall height
`depth - cornerRadius`. Both must be positive. The round must remain a regular
torus along every arc, and the complete channel must fit on the support.

The [bull-nose flower groove](../../../fixtures/Canonical/Features/PathFeatures/bull-nose-flower-groove.firmament)
uses a lobe circle and a valley circle to trace one sector. A full
`Radial Pattern` joins six sectors into one centerline with the cutter's start
at the tip of the first lobe.

For a straight channel that exits the stock at both ends, use `ends: Open`
on `face(AddName.Bottom)` in a constant-section Compose. The
[CTC-04 rail](../../../fixtures/Regression/Decompile/ctc-04.firmament) uses
a named `Line2` in a Concept Struct. The path reaches both straight end edges
at right angles. Set `width` to twice `cornerRadius` for a semicircular
floor, and set `depth` greater than the radius to leave straight walls.
The cutter must clear the rest of the stock and its existing boundaries.

Use one open groove per exposed Add bottom. Several disjoint Add bottoms
can carry open grooves in the same `Modify`.

A `Hole<Shaft>` in that `Modify` with `from` set to an entry
Construction Plane and `end: ThroughAll` can cross the channel. The plane
normal points into the first outside wall, and `center` locates the drill on
that plane. Each drill must meet the two walls of a single channel and the
opposite outside wall at right angles. Each circular opening must fit on
its face. One drill emits two coaxial bore segments in the one solid.
Parallel drills can share the entry plane and use different centers.
Use `aetheris inspect` on the Firmament source to list the grooves and drills
admitted by the engineering build. On the exported STEP, the same command
reports body topology. Use `aetheris validate` to check modeling assertions too.

## Cylindrical grooves

[shaft-seal-groove.firmament](../../../fixtures/Canonical/Features/PathFeatures/shaft-seal-groove.firmament)
declares a coaxial Circle2 with the shaft radius, then uses:

```firmament
Modify Shaft {
    Groove<Rectangular> SealSeat {
        on: face(Shaft.OuterWall)
        path: Layout.Seal
        station: 20mm
        width: 4mm
        depth: 2mm
    }
}
```

`station` is the axial center measured from the stock base (Z = 0). Width is
axial; depth is radial into material. `OuterWall` cuts inward, and `InnerWall`
cuts outward. The latter requires a top-open `Cylinder<Hollow>` host; its guide
circle radius equals the inner radius. See
[bore-seal-groove.firmament](../../../fixtures/Canonical/Features/PathFeatures/bore-seal-groove.firmament).
Both rectangular and semicircular sections are supported. The cut must leave
positive wall and axial end margins.

These constructs define geometry. An O-ring gland's squeeze, fill, clearances,
material compatibility and pressure suitability require separate engineering
requirements; a groove is not an automatic seal-design approval.

## Ball-end raster

A `Raster<BallEnd>` in `Compose` models the surface left by an upright
ball-end cutter making parallel passes across a rectangular blank. The
[ball-end raster example](../../../fixtures/Canonical/Features/PathFeatures/ball-end-raster.firmament)
includes a valley and a crest in its cutting path.

`stock` names a Concept Box. `radius` is the ball radius. `passes` lists
the ordered Y coordinates. `path` lists the absolute `[x, z]` coordinates
of the bottom tip of the cutter, in increasing X. Each pass uses the same
path. The materializer derives cylindrical bands, exposed spherical
patches, and the common trim between passes. The result exports to STEP
and STL.

Each move goes along a straight line and the first and last stations must
extend at least one cutter radius past the stock ends. The passes must
overlap, cover the full width, and leave a positive floor. Keep full-radius
neighborhoods of path corners clear of the stock ends and of one another.
Use one raster per Compose. Rotary cutter motion, seats and drills on the
cut surface, and partial-width machining remain unsupported by this form.

For different passes sampled from a height law, use `path` for the X
coordinates and add `height`, a length expression in `x` and `y`.
`Linear(from, to, count)` can supply either coordinate list, including
both ends. The [sine raster](../../../fixtures/Canonical/Features/PathFeatures/ball-end-surface-raster.firmament)
uses 41 passes and evaluates its height at 23 stations per pass. The tool
moves straight between consecutive stations.

The height-law form requires passes on both stock sides. Adjacent passes
must be closer than one radius, and the tip height difference between
them must be smaller than the lateral advantage of the nearer ball.
The compiler also checks that the path slopes keep the cutter corners
separate and each shared ridge crosses those corners unambiguously. It
trims the analytic cylinder and sphere supports with shared space curves.

## Ball-end dome

`Dome<BallEnd>` in `Compose` traces the finished surface produced by a ball
held normal to an equatorial dome. See the
[five-axis dome](../../../fixtures/Canonical/Features/PathFeatures/five-axis-dome.firmament).

`radius` is the nominal dome radius and `cutterRadius` is the ball radius.
`meridians` sets how many passes are spaced evenly around a full turn.
`from` and `to` bound each pass's latitude. `polarPasses` counts the latitude rings starting
at `to` and ending one increment short of the pole. The cutter also touches
the pole. The meridian approach reaches the equator. The compiler derives the
first sector's shared sphere and torus trims and rotates them into one
finished boundary.

An optional `SpotDrill` patterns coaxial spot faces and blind drill points.
`count`, `latitude`, and `phase` locate the pattern. `seatStation` and
`tipStation` are distances from the dome's center along each local outward
axis. `seatRadius` and `drillRadius` give the cutter radii, and
`pointAngle` gives the drill's included angle. The repeats divide the
meridian count evenly and must clear their repeat boundaries and the
approach and polar bands. The cutter must cover adjacent passes and the
first polar band must have a regular ring torus.

## Current limits

- Planar ribs/channels require a direct Box's top support (`+Z`, `Top` or
  `face(Body.Top)`). Other faces, Extrude/Compose and imported-body hosts reject.
- Cylindrical grooves require coaxial full circles on a direct Cylinder or
  top-open `Cylinder<Hollow>`, with no bottom blend. Cylindrical ribs,
  axial/helical cylinder channels and arbitrary surface paths reject.
- Open arcs require Flat ends and a positive sweep of at most 180 degrees.
  Closed rectangular and bull-nose grooves on Box tops admit compound Paths.
  Arbitrary sections reject; junctions use separate named ribs.
- Planar footprints must remain strictly inside the support. Rib networks use
  exact line/arc arrangements. Grooves remain separate; their interactions reject.
  Groove-only sets retain conservative disjoint XY envelope admission.
  Cylindrical groove axial envelopes must be disjoint.
- Box ribs/channels may combine with the bounded holes and perimeter finish
  described above. Perforation, Thread and mixed cylindrical-groove operations
  remain unsupported. No requested operation is silently dropped.
- A rib top may not collapse under draft; a groove must leave positive material.
  No base fillet, molding-release certification or automatic rib placement is
  implied. Mold AutoRib reviews eligible source edits between declared standoffs.
- Construction points and guides must have unique names, including across
  Concept Struct scopes. Non-XY construction frames are
  rejected for these support-local feature consumers.
- Feature names and source provenance are retained. This does not introduce
  public selectors such as `face(Stiffener.Top)`.
- Volume assertions on these composite bodies use the exact boundary integral;
  SDF measurement is not qualified for them.

Related: [Profiles and construction](../reference/language/profiles.md),
[material offsets](material-offsets.md), [Mold](mold.md),
and [solids and features](../reference/language/solids-and-features.md).
