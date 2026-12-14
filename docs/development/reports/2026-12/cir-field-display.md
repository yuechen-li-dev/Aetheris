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
profile or extrusion distance changes the retained field identity. Shader
reuse is described below.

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

## Reusing code across dimension edits

Visual TypeScript generics in the Copeland source tree specialize a typed
plan. A static dimension would still specialize the code for each value.
The published Copeland.TS.Backend.Wgsl 0.1.0 used here also rejected a
generic graphics helper and rejected adding arbitrary float4 fields to
the canonical material. The same compiler accepted a typed Texture2D<float4>
and sampler. This is the binding used here. A newer producer with flexible
material layouts would be worth testing against the draw times below.

`LowerForDisplay` assigns each operand a slot by position, including inverse
transforms and section coefficients. Coincident values remain independently
editable. The existing standalone `Lower` still emits a closed field.
The template fetches the packed operands before the divergent march, then
passes the same arguments to the distance and normal samples. Packing is
bounded to 128 texels. Larger fields fall back. The shader cache key includes
the source, argument count, template and compiler. A hit rebinds source
identity to the current packet. The full field identity includes the float
values. Telos shares the pipeline and owns a separate parameter row per draw.

The Helios edit benchmark checks 21 successive resizes across a bracket,
a drilled plate and a rounded profile. It checks actual module and pipeline
objects, pixels on both sides of each moved edge, and two simultaneous
plates with different bores. A rejected or missing parameter row must
request fallback even when a sibling already validated the pipeline.
See HeliosCAD `docs/development/reports/2026-12/field-display.md` for
measurements. Cold creation and steady draw cost remain distinct from edit
latency. No additional device feature is required for float filtering.

### AOT qualification finding

The mixed-hole box test intermittently failed with a WASM out-of-bounds
access when applying the +X rim fillet after preview. Four diagnostic
reproductions had the same stack. A symbol-enabled relink produced the
same SHA-256 for the native WASM. It mapped the fault to Mono's
`mono_object_isinst_vtable_mbyref`, reached through
`Enumerable.Concat<EdgeId>` in `BuildWithHoleTopology`. The precise cause
inside the runtime is unknown. The builder now lists the distinct rings
and connectors directly in the original curve order. An unfinished top
shares the shoulder ring and contributes no separate edges.

To replay, run the production Playwright graph-authoring test matching
`a Box accepts` with `--repeat-each 8`. A successful run also checks the
refused radius, STEP surface types, and final face count.

## Native material experiment

Copeland `ec68bb8771cde8987347e67e647613d2cde6de3c` accepts additional
`float4` members in a Visual TypeScript material record. The runtime
expressions in the generated field and its pixel shader use `let`, which
both compiler versions accept. The published 0.1.0 compiler still builds
the three-binding variant. See the [SDK build instructions](../../../../Aetheris.Web.Runtime/sdk/README.md#reusing-a-field-shader)
to opt into the local compiler.

The uniform variant keeps the tint and roughness at offsets 0 and 16.
Telos checks binding size against the actual parameter count and writes
geometry starting at byte 32 when the source identity changes. The frame
update only touches the header. The largest admitted layout has 128
vectors and occupies 2,080 bytes. Compiler probes at 4, 32 and 128 vectors
confirmed this packing. The provider checks reflected offsets, sizes and
field count before accepting a shader. The two layouts have separate cache
keys even if field source and parameter count match.

The same AOT worker can force texture-backed parameters with
`deferred-texture` for a single-part comparison. Assembly policy, picking
and export are unchanged. See the Helios field display report for the
editing and drawing measurements.
