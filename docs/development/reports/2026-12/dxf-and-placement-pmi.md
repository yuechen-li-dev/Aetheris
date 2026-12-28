# DXF drawings, and PMI between features

## What was added

- **`Location` between two features or from any flat face**, with `along: X|Y|Z`, and **`Dimension` on a Profile segment's
  radius** (`Outline.Corner.Radius`, or a list). The compiler measures them on the built body; nothing is typed twice.
- **The drawing reader** (`Aetheris.Kernel.Firmament/Drafting`), moved here from HeliosCAD's AutoCAD add-in, which now uses it.
- **A DXF reader** (`DxfReader`), written from Autodesk's DXF Reference. No library.
- **`Profile X = Dxf { … }`** (`DxfProfiles`) and **`aetheris dxf`**.

## An inline drawing is written out before compilation

`Dxf { … }` becomes a layout and a Profile on the line where it stands, before any other reader sees the source. So a
Compose, PMI, a Template and an assembly part all work with it, and nothing downstream knows about DXF. Places are mapped
back through the same edit list that units use. The module graph does the same for each file it reads, relative to that
file.

The two uses differ in what an unread object means. For a dimensioned part it is reported. For an outline it refuses the
build, because nobody is looking at a list there.

## AP242

- An `along` distance writes the CAx-IF `orientation` placement, whose x axis is the measuring direction. Without it,
  another program reads a 40 mm distance between holes 50 mm apart as wrong.
- A basic dimension is now marked `theoretical`. Before, only our own property record said so.

## Bugs found on the way

- **A rounded corner at an arbitrary angle could fail in `Compose`** (about 6% of random plates, "two boundaries touch only
  at a point"). A line and its round are tangent at their shared end, and rounding gave them a second crossing 1e-6 mm
  away: longer than the split tolerance, shorter than a vertex. A crossing within a vertex's reach of an end that both
  curves share now is that end.
  NIST CTC-03's flat blank had three of these slivers, which recovery repaired. It is now recovered as `Exact`, with the same area.
- The drafted source rounded coordinates to six decimals, which broke arcs on turned parts. It now keeps the digits
  unless the value is short.
- Two in the drawing reader, there since the AutoCAD add-in: edge-to-hole sizes were left out on parts with straight
  sides, and a tolerance frame was multiplied by the drawing's scale factor.

- An edge-to-hole `Location` was drawn without its tolerance in 3D. The STEP file always had it.
- ISO 2768 defaults gave outside corners the table for sizes: ±0.2 for an R10, where the standard has ±1. They now use the
  table for external radii (`externalRadius` in a policy). Radii in openings keep the table for sizes.

## Checked

- The bearing plate fixture was written by ezdxf, not by us. It builds to its analytic volume from loose lines,
  polylines, R12, inches, no unit and half scale.
- 220 random drawings outside the suite, also written by ezdxf: turned, mirrored (extrusion −Z), R12 to R2018, mm and inch,
  through both routes. All built, largest relative volume difference 7e-12.
- No file from AutoCAD itself, or from a real shop, has been tried yet.

## Not read

Splines, ellipses, blocks, multileaders, slanted dimensions, blind holes. DWG is not planned.
