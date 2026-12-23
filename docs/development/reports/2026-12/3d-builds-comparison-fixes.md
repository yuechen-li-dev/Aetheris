# Bugs found by the 3D Builds comparison

A side-by-side run of Aetheris and 3D Builds on the same parts, with OpenCascade as the referee, exposed three bugs and a gap in edge finishes.

## Imported STEP re-exported with its units out of order

`Step242Exporter` wrote `GLOBAL_UNIT_ASSIGNED_CONTEXT` before `GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT` whenever the
file declared an accuracy, which every re-exported import does. Part 21 requires the partial records of a complex
instance in alphabetical order. OpenCascade ignored the context and read cone angles in degrees: the 59 degree drill
points of NIST CTC-01 became 1.03 degree cones, and the part lost 15,334 mm3. Our own importer accepts either order, so
the re-import check could not see it.

`Step242TextWriter.AddComplexEntity` now sorts the records. A test checks the order in every complex instance of the
re-exported CTC-01. OpenCascade reads 14,644,823.29 mm3 for the source, the passthrough and the moved-hole revision.

## Fillet refusals that said "radius 1 mm"

For selected edges, the rolling ball takes a scale for its largest-radius search, and the builder's messages printed
that scale. They now name the radius that was authored, or all of them when edges have different radii.

## GD&T that contradicts its faces

Export accepted a cylindrical position zone on a flat face. It now refuses a cylindrical or spherical zone on flat
faces, Cylindricity off a cylinder and Flatness on a cylinder, as `pmi-geometric-tolerance-inapplicable`.

## Chamfers and fillets on circular rims

Compose could round a circular rim only when written `on: face(Boss.Top)`, and could not chamfer one at all. An
extruded circle took neither. BrepBench did not show it, because its rims are plain cylinders (`face: +Z`) or a paired
rim and root fillet, each with a planner of its own.

- A rolling ball of radius d touches the faces of a square edge at distance d from it, along the boundary of the 45
  degree chamfer of setback d. `LocalRounding` now builds that chamfer from the same plan: a cone or plane per strip
  instead of a torus or cylinder, and straight seams. The clearance proved for the ball covers it. Fillets and chamfers
  can share one construction if they do not touch.
- Named caps and `Bore.Entry`/`Bore.Exit` accept chamfers. `target: ring.Outer; on: Top` and a circular Base's
  `target: Boundary` go to the named cap.
- The stock rim planners split a whole circle into four arcs, as the Compose arrangement does. They had measured its
  area as zero.
- Asking for a fillet and a chamfer on one rim is refused.

`CircularRimFinishTests` compares every combination of body, selector and finish with its closed-form volume.
OpenCascade reads the pedestal of `round-boss-rim.firmament` at 83721.52019036701 mm3, which is the closed form.

## Known limits

- Clearance is that of the whole ball, so a hole near a rim limits both finishes more than their own surface needs.
- Hole rim finishes cannot be combined with other edge finishes in one Compose.
- `face: +Z; target: Boundary` on a Compose with a boss still means the rim of the Base.
- Moving a hole on an imported part drops the source PMI. Since fixed: [source PMI across hole edits](source-pmi-across-hole-edits.md).
