# Telos: custom passes, batching, shadows

Verdict: **Success**, 2026-12-29.

**Why.** Mara had to bypass `TelosHost` because it had no way in for other shaders. Looking for the cost of
repeated parts showed a larger one: `fromDisplayMesh` emits a line per edge per occurrence, and each line was a
draw with its own uniform write every frame.

**What changed**
- `frame.wgsl`: one block for camera, lights and shadow map, shared by built-in shaders and custom passes.
- `surfaces.ts`, `strokes.ts`: per-occurrence and per-line state in storage buffers; one draw per definition and
  per run of lines; frustum culling for meshes.
- `passes.ts`: `host.addPass`. Each call is submitted under its own error scope, so a broken pass is dropped alone.
- `shadows.ts`, and a `physical` shading branch: optional, off in both products.
- `demos/mara` runs as a custom pass; its private copy of Telos is gone.

**Sources.** Aurelian's own code is device plumbing and contracts; it has no culling, shadows or PBR yet. The GGX
functions and the frustum test come from the Stride reference bundled there (MIT, see THIRD_PARTY_NOTICES). Its
snapshot has no shadow maps, so those are new. Stride's `VisibilityBeckmann` there reads `2577 * c * c`; the published
fit is 2.577. Not used here.

**Evidence** (software WebGPU, two CPU cores)
- 2,000 occurrences with six edges each: 14,000 draws to 2; frame encoding 31.8 ms to 0.7 ms; first `setScene`
  198 ms to 63 ms. The two pictures are identical.
- Ten scenes (perspective, orthographic, themed, grid, leaders, 2x pixels, all AA modes, empty): zero differing pixels
  before and after. Helios's mounting plate (field, edges, grid): zero.
- `tests/host-witness.ts`: draw counts, culling that does not change the picture, five sabotaged passes contained,
  shadows only darken, AA round trip, nothing left after disposal. Run it with `scripts/qualify-three-telos-host.mts`.
- Telos unit tests 34 of 34. Cadmata client 102 of 102. Helios 466 pass, 3 fail: gallery parts newer than the SDK
  build on that machine, none of them viewport code.

**Not run.** `browser-witness` and `taa-witness` need generated CIR artifacts and Edge. No timing on a real GPU.

**Left.** Fields take one draw each and stay outside shadows and physical shading. Lines are not culled.
