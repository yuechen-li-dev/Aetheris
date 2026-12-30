# Three Telos

Three Telos is an engineering display layer that uses Three.js where Three.js is useful and replaces it where engineering visualization requires stronger guarantees.

Reuse upstream data structures. Own downstream GPU behavior.

Three Telos is [MIT licensed](LICENSE), unlike the rest of Aetheris. Its only runtime dependency is `three`.

Mesh and line shaders are standalone `src/shaders/*.wgsl` source files. The TypeScript loader fetches their static asset URLs before requesting a GPU device; load failures fail initialization with `telos-shader-load`. Package and native browser witness builds copy these files alongside the emitted modules. Vite rewrites the same URLs for production assets. WebGPU validates WGSL during module/pipeline creation. CIR field shaders continue through Copeland's typed VTS compiler.

The optional `TelosHost.create(canvas, diagnostic, signal, { residentPrisms: true })`
path uses `src/shaders/prism.wgsl`, which the web SDK also ships, on the render device. Pass the original
`fromDisplayMesh(model.mesh)` definitions. Use `triangleRange` for overlays
to keep a single GPU buffer per definition. Cloning a definition by spreading
its fields requests the ordinary CPU mesh. A pick expands a CPU proxy only
when its ray reaches the bounds of a prism. Unsupported plans and missing
compute support use ordinary uploads. `metrics.residentDefinitions` counts
current definitions. `metrics.prismDispatches` and `metrics.prismUploadBytes`
are cumulative. `prismFallback` records a pipeline or dispatch failure.

This package owns the device, attachments, camera, ray query, raw mesh/field/line submission and lifetime. Three 0.183.2 supplies math and input adapters, never a GPU renderer. See `docs/release/THREE-TELOS-X0.md` and `docs/release/THREE-TELOS-X1.md` in the repository for qualification and product boundaries.

`fromDisplayMesh` projects compiler-qualified definitions with matching generated
shader artifacts into normal fields. It retains authoritative bounds, occurrence
transforms and resolved material. Eager packets supply an invisible BRep picking
proxy and a visible mesh during shader validation or rejection. Deferred part
packets keep bounds and outlines during validation. Listen to
`host.onFieldValidated` and check `host.needsFieldFallback(field)`. Request
the session proxy and set the scene again on rejection, before picking or
before switching to per-face inspection.
Telos compiles WGSL for the GPU; it never compiles CIR or generates shader source.
The shared typed field source lives in `Aetheris.Kernel.Firmament/Display/telos-field.v.ts`.

`telos-field-rays/2` adds metallic at vertex location 6; tint/opacity and roughness
keep the canonical 32-byte material uniform. The prior rays/1 substrate ABI remains
supported. Field lighting is a bounded diffuse/specular approximation, rather than
pixel-identical mesh shading or a PBR qualification. Rigid occurrences are admitted;
non-rigid product occurrences retain their mesh fallback.

`host.inspectDisplay()` and the canvas `data-telos-display`/`data-telos-field-draws`
attributes expose definition/binding state, actual fields and mesh surfaces,
separate picking-proxy counts, submitted fields and GPU cache counts. Shader source
is not dumped. Obsolete field program references and draw buffers are released
when geometry changes; unchanged occurrences/materials reuse program state.

World-space meshes and lines accept explicit `depthMode`: `depth-tested`, `depth-biased`, or `always-on-top`. Overlay meshes can be unlit with alpha blending and do not write depth. Line widths are CSS pixels. Products may project DOM text with `camera.project`/`unproject`; `beforeFrame` supplies the host-owned projection cadence after camera matrices update and before GPU drawing. No React or font engine lives here.

`setDynamicLines` updates a bounded set of world-space lines identified by stable IDs. An unchanged ID, segment count and depth state retain vertex and uniform buffers. Call it within `beforeFrame`, or request `invalidate()` after an external update. Removing an ID releases its resources. `setScene` similarly retains unchanged draw/proxy resources across selection and filter updates. Immutable geometry arrays remain the definition identity contract.

`overlayId` carries product-owned pick identity. DOM buttons receive their own DOM events; GPU picking prioritizes always-on-top authoring meshes, dynamic overlay leaders, construction lines/surfaces and then model geometry. Hidden or depth-occluded overlays do not steal geometry picks. This supplies graphics interaction identity, not CAD selector authority.

## Batching and culling

Opaque occurrences of one definition share an instanced draw. Consecutive lines with the same depth
behaviour share one draw, whatever their width, colour or transform. Per-occurrence and per-line state
lives in storage buffers that are written when the scene or presentation changes, not every frame.
Mesh occurrences whose world box lies wholly outside the camera are skipped; definitions without a
finite box never are. Translucent meshes are sorted and drawn one by one, overlays keep scene order.
`metrics.draws`, `metrics.instances` and `metrics.culled` describe the last frame. Fields still take
one draw each, and lines are not culled.

## Custom passes

`host.addPass(pass)` draws your own shaders in the host's scene, sharing its camera, depth, antialiasing
and lights. Each pass is an object:

| Member | When it runs |
| --- | --- |
| `id`, `stage` | `opaque` (default), `translucent` or `overlay` |
| `setup(context)` | once; create buffers through `context.resources` |
| `pipelines(context)` | after `setup`, and again when antialiasing changes the sample count |
| `prepare(context)` | every frame before drawing, with `context.encoder` for compute and copies |
| `draw(pass, context)` | every frame, inside a render pass on the shared attachments |
| `castShadow(pass, context)` | depth only, while the presentation has shadows |
| `bounds()` | world box for `fit` and for aiming shadows |
| `animated` | true, or a function, to keep frames coming |
| `dispose(context)` | on removal, rejection or host disposal |

Prefix your WGSL with `context.frameCode` and put `context.frameLayout` first in the pipeline layout to
use `telos` (camera, lights), `telosShadow`, `telosHemisphere` and `telosDisplay`. That group is bound
for you; your own bindings start at group 1. A pass may instead bind its own group 0 and use
`context.projection`.

`addPass` returns a handle with `status`, `error`, `ready` and `remove()`. Every call into a pass is
recorded, submitted and validated separately. If it throws, or the GPU rejects a shader, pipeline or
command, that pass is removed, `handle.error` says why, and the viewport keeps drawing. Do GPU work
inside these calls: errors raised elsewhere, such as an event handler, still stop the viewport, and
nothing survives a lost device.

`demos/mara/web/character.js` is a complete pass with compute, skinning and hair;
`tests/host-witness.ts` has a short one.

## Shadows and physical shading

Both belong to the presentation and are off unless asked for:

```ts
host.setPresentation({ ...presentation, shading: "physical", shadows: { strength: 0.8, softness: 1.2, resolution: 2048 } });
```

Shadows come from the key light through one map fitted to everything that casts. The map is redrawn when
the scene, the light or an animated caster changes, not when the camera moves. Large scenes share its
resolution, so small parts in a big assembly get soft shadows. Translucent meshes and overlays do not
cast. `physical` uses GGX with roughness and metallic, lit by the presentation's lights and hemisphere;
there are no environment maps. CIR fields keep their own shader: they neither cast nor receive, and look
the same in both modes.

## Native presentation

`setPresentation(TelosPresentation)` supplies a static procedural backdrop,
key/fill/hemisphere mesh lighting, roughness highlights, coloured rim light,
selection accent and physically spaced minor/major reference-grid palettes.
Backdrop/grid colours are display encoded; lighting colours are linear.
`background.wgsl` and the mesh shader are real packaged source assets. One
fullscreen triangle renders the backdrop without writing authoritative depth;
one pipeline per sample/attachment configuration serves every preset.
Presentation never changes camera, topology or source selection. An update
resets optional temporal history and requests an on-demand frame. Unthemed
callers retain the prior mesh lighting. CIR field shaders keep their existing ABI.
`shadows` and `shading: "physical"` are optional (below). No HDR bloom or physically simulated atmosphere is claimed.
See `docs/public/firmament/viewport-themes.md` for the product choices.

## Surface inspection

`inspectSurfaces(scene, mode, isolatedFace?)` is the shared Cadmata/Helios inspection
projection. Modes are `normal`, `surfaces`, `wire`, `overlay` and `patches`.
`surfaceInspectionFaces(scene)` enumerates source faces from individual meshes,
packed definition ranges and retained field proxies. Isolation keys contain both
occurrence and face identity. Projection never modifies the camera or source scene.
Packed faces share complete immutable geometry and GPU buffers; `triangleRange`
restricts drawing and picking while retaining original definition triangle indices.

Whole-model views keep actual fields. Per-face field inspection uses the retained
BRep proxy explicitly; products must label that distinction. Source edge IDs stay
authoritative. If face-edge adjacency is absent, isolated wire shows occurrence
edges rather than guessing adjacency from triangles. See the repository's
`docs/public/firmament/surface-inspection.md` for human controls and capture usage.

## Experimental temporal AA

`SpatialOnly` is the production default: four-sample MSAA shares one multisampled color/depth pair across surfaces, topology and overlays, then resolves once to the canvas. Lines also retain derivative coverage. Field shaders execute their existing center-ray ABI; MSAA does not qualify analytic field silhouette coverage. `None` uses one sample. `host.setAA("TAA")` enables a single-sample fixed-weight temporal experiment; `host.setAA("TAAUtility")` enables its generated Copeland utility policy. Both remain disabled by default. See `docs/release/TELOS-TAA-X0.md` for the temporal silhouette blocker and `docs/release/VIEWPORT-FINISH-X0.md` for product qualification.

Optional debug values are `policy`, `confidence`, `motion` and `depth`; seed a color view first. Debug reads frozen color history and never accumulates its visualization. The shared host owns eight bounded physical-pixel Halton samples, surface color/depth history, reprojection and invalidation. Picking, PMI and overlay projection use the logical camera. Scene/appearance/occurrence updates through `setScene` reset history; object-transform reprojection is not claimed. Topology and authoring overlays render after resolve. Temporal textures remain allocated after switching back to spatial mode until resize/disposal.

The actual decision source is `fixtures/three-telos/temporal-policy.v.ts`. Regenerate the packaged policy using `scripts/prepare-telos-temporal-policy.ps1` with an explicit Copeland checkout; this compiler is an offline build input, not a browser dependency. Missing optional temporal assets or pipeline support preserve spatial startup. Timestamp-query timing is optional. Qualification must submit `readPixels()` immediately after `render()` before yielding a browser frame, because the canvas swap texture can expire.
