# Cylinder display and mesh export

A 20 mm diameter, 20 mm long spacer with a 6 mm through bore showed vertical
lines along the outer wall in Helios. The lines came from the boundaries
between four patches of the same cylinder. The bore also had a periodic seam.

Display projections now omit edges with two uses on the same cylindrical wall.
The check uses the analytic axes, radii and axis locations. Open edges, rims
and junctions between different cylinders stay visible. The BRep keeps every
edge for tessellation, inspection and STEP exchange. The same rule runs on the
deferred outline and the completed mesh.

For fitted views and triangle exports of planar, cylindrical and conical bodies,
the circular sampling step targets a sagitta of one part in 16,000 of the fitted
diagonal and at most 5.625 degrees per chord, subject to the segment budget.
Opposite boundary negotiation uses the same count as sampling. Explicit
tessellation settings and analysis meshes keep their existing tolerances.

Extending the refinement to all surface types introduced 424 orientation
conflicts on NIST FTC-11 and three open edges on STC-10. Bodies that also use
spline or doubly curved surfaces retain their existing sampling until those
charts can agree on boundary refinement. Their cylinder seams still use the
new visibility check.

## Helios browser downloads

| Spacer STL | Before | After |
| --- | ---: | ---: |
| Outer rim segments | 32 | 152 |
| Triangles | 908 | 3,496 |
| Signed volume, mm³ | 5,680.270 | 5,716.449 |
| Absolute relative error against 1,820π mm³ | 0.655% | 0.022% |
| Unpaired directed edges | 0 | 0 |

Both downloads came from the cylinder and bore workflow in Chrome.
The STEP and Firmament files were identical byte for byte. The regression
checks the STL against the analytic volume with a 0.05% error limit.
The kernel regression checks both ends and both radii after a STEP round
trip at outer radii of 1, 10 and 100 mm.

The affected lane including slow tests passed all 7,765 tests in 20 projects.
The Helios Chrome replay passed ten cases across field display, the hobbyist
workflows and surface inspection, including picking with WebGL. These were
local development WASM builds.
