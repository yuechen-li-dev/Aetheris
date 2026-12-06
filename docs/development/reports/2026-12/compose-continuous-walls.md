# Compose walls that run whole through section levels

Groundwork for cut 2 of retiring the box-hole boolean (see `release-2.1.0-gate.md`). A Compose body was split at
every section level, even where nothing changes there. A box side was two faces wherever a counterbore floor or a
pocket floor sat. That splitting comes from how the section stack is built, not from the part, and it got in the way
downstream: rounding every edge refused such bodies, PMI on a side named two faces, and drill mouths met seams that
were not there in the design.

## Construction

- **Walls run whole through levels.** A wall whose curve is the same in consecutive slabs is one face over all of them,
  provided no cap uses its edge at the level between. Planar and curved walls are treated alike.
  - Vertical edges are cut at every level where a wall ending on them starts or stops (variable-section intervals
    included), so the walls on either side share the pieces.
  - Not applied to drafted stacks or stacks with a roof.
  - Hole walls are still four quarter faces each. A single seamed face was tried. It halves the verification mesh's
    sampling of the circle, because the segment budget is per face, so the bounded volume checks miss their
    tolerance. It also makes `BrepSplitFaceMerge` give up on stacked holes. Changing either is a tessellation-budget
    change, not part of this work.
- **Flat-floored blind holes.** `Hole<Shaft> { end: Blind d; termination: Flat }` entering the top is a prism from the
  floor up. A flat floor anywhere else is refused with `compose-flat-blind-hole-unsupported`.
- **`Require` on a Compose hole.** A semantic constraint such as `Actual: Mount.Diameter` reads the diameter of a Hole
  declared in a Modify of the Compose, so `HoleDiameter { From: <Require> }` projects onto Compose holes.

## Readers made general enough for these bodies

- **Prism volume** (`ExactVerticalLineArcPrismSectionIntegration`):
  - A side wall may span several levels. The section between two levels is traced from the bottom edges of every
    wall spanning it, joined where they meet in plan.
  - A vertical face that is not an extrusion of its bottom edges makes the recognizer decline, and the body falls to
    the boundary integral.
  - A bottom edge may be split where the top one is not.
- **Rectangular plate** (`BrepRectangularPlateQuery`): a hole's wall may be one seamed face or several faces of one
  cylinder that together go once around. `RectangularPlateHole.Walls` lists them, and drawing PMI matches any of them.
- **Exact bounds**: `Assert Bounds` measures any body bounded by planes, cylinders and cones from its line and
  circular-arc edges (`ExactRuledBoundaryEdgeExtrema`).

## Behaviour that changed

- Fewer faces on Compose bodies whose walls pass section levels:
  - boss-and-pocket block: 20 faces (was 32);
  - tray-concept mold check: 16 draft-short walls (was 24);
  - CTC-01 X4 blockout: 16 hole-wall faces (was 32).

  CTC-01 itself is unchanged (113 faces), because its merge pass already joined these faces.
- PMI on a side that passes a level names one face.
- `pocket-split-face` now rounds every edge; it used to be refused.
- `fixtures/Invalid/ProfileComposition/construction-plane-blind-drill-mouth-crosses-slab` now builds. Its two slabs
  share one outline, so the mouth meets no seam. It moved to `valid/` as `construction-plane-blind-drill-mouth-at-merged-slab`.
  The two tests of a mouth split across a coplanar seam were rewritten as one test: a mouth across that level opens
  one whole side.

## Corpus

1,741 `.firmament` files in Aetheris and the Helios fixtures were built before and after. Two that were refused now
build (the two above). None that built is now refused.

## Not yet on

`FirmamentV2Parser.LowerBoxHolesToCompose` builds a size-based `Box` plus a hole-only `Modify` as `Compose { Base }`.
It is written, and an early run of all 1,741 files built through it, but it is not called yet. The box-hole route
carries hole correspondences, wall roles, PMI wiring and multi-hole blind behaviour that the Compose route does not
reproduce yet; switched on, 56 tests failed. That parity is gate item 2.1.
