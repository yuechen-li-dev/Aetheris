# Authored fields and deferred part display

The compiler now recognizes rectangular stock directly on the final authored
boundary. It checks manifold incidence and the existing complete plate query,
including inward walls, disjoint circular openings, caps and all trim edges.
The display specialization budget is 22 faces. A higher count or an uncovered
face keeps the mesh. Marking invalidates a retained field. Imported volume
qualification and the exported-primitive flag are unchanged.

Across 16 mechanical Helios examples the retained field count went from zero
to two of 99 definitions. Mounting plate and Checked plate are the two hits.
Analytic face supports alone do not establish solid occupancy. The four-hole
pattern fixture also qualifies. A blind shaft stays on the mesh path.

The deferred worker path emits edge polylines and face metadata before any
body display triangles. It retains a lazy full projection of that revision
for picking and export. This saves initial display work only. PMI, analysis
and other compilation stages may still generate geometry. Assemblies and
scenes retain their normal display packets.

The Helios benchmark checks WebGPU occlusion with a plane behind and in front
of the plate in both camera modes. It also checks identical GLB bytes before
a pick, stable topology, changed shader identity after editing a bore, and
last-good picking after a rejected edit. See the sibling HeliosCAD repository,
`scripts/benchmark-fields.mjs --aot`. The affected lane with slow tests passed
all 20 selected projects. The SDK and Telos suites passed 26 and 24 tests.

Field display is viable for these parts. Keep the BRep for engineering operations.
No surface intersection or arbitrary-profile lowering is implied.
