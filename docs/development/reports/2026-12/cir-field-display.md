# Authored fields and deferred part display

## M0 and M1 — drilled stock

The compiler recognizes rectangular stock directly on the final authored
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

## M2 — straight extrusions

The extrusion plan owns the section, construction plane and depth range.
The display field uses that plan after successful boundary construction and
a manifold check. It carries no exported-primitive volume authority. A changed
profile or extrusion distance changes the generated shader identity.

For a valid closed section, the nearest point on each line or circular arc
gives the unsigned distance. Splitting arcs at quadrant boundaries makes the
crossing test monotone. A half-open ray test across all loops handles concave
corners and bores independent of loop direction. The finite depth interval
supplies both caps. The CPU tape and Visual TS generator consume the same
canonical spans. The interval evaluator uses the local box centre and half
diagonal. There is no new gradient or affine enclosure implementation.

Keep the mesh for draft, unsupported curves, unresolved joins, collapsed
edges and more than 32 spans. Later feature edits must qualify on their own
final geometry. The rule does not infer fields for arbitrary imported BReps.

### Gallery replay

For each non-scene showcase entry, compile the root with its sibling documents.
Count a part's Cir or each assembly DefinitionCir with qualification
`cir-qualified` once per definition. Count all DefinitionBodies in the
denominator, including definitions without a field.

| Group | Retained / definitions |
| --- | ---: |
| Standalone parts (Simple bracket, Mounting plate, Checked plate qualify) | 3 / 12 |
| ATLAS | 22 / 24 |
| Guitar | 45 / 56 |
| Planetary gearset and seated fastener | 0 / 7 |
| Total | 70 / 99 |

Only standalone parts defer the display mesh. The 67 new assembly
definitions keep their prepared meshes to avoid extra shader compilation
and full-screen draws. The count describes representation coverage.
It does not establish interactive assembly performance or SSI viability.
