# L2c · Picking in large assemblies

The [L2b conveyor](large-assembly-interference.md) took a median **1,533 ms** to select a roller. With the same eight rollers and the same Playwright element-based timing probe, the median fell to **54.4 ms** (28× faster), with a worst sample of 72.9 ms. All eight selections resolved to the correct occurrence. Opening the file still costs several seconds.

## What a click costs

Local Helios production WASM, Chrome 159, Telos WebGPU, Ryzen 7 7700X, RTX 3070, 1600 × 960 at DPR 1. Each row covers 100 distinct picks in the fitted top view with edges on. The recipe supplies world coordinates before picking. The driver avoids the floating selection card and checks the exact occurrence, topology ID, face or edge overlay count and absence of a whole-body highlight. All 300 passed.

| 10,000 bodies | Open (s) | Move p95 (ms) | Click median (ms) | Click p95 (ms) | Worst click (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Conveyor, Auto, roller faces | 5.85 | 9.2 | 24.6 | 25.2 | 34.5 |
| Boxes, Auto, top faces | 5.47 | 31.9 | 28.1 | 48.5 | 64.4 |
| Boxes, Edges, top rear rims | 4.77 | 29.8 | 25.5 | 46.1 | 61.0 |

Move measures the mouse dispatch round trip. Click starts immediately before Playwright sends the click and ends one animation frame after the correct highlight state is observed. These are browser timings. They include driver overhead and exclude physical display latency. The distributed runs query the canvas inside the page, avoiding a remote element preview of potentially megabytes of renderer diagnostics. Compare L2b to the eight-pick figure above. Open starts at local file input in an already loaded workspace and ends two frames after Ready with the expected body count. Each row has one open. Mesh fallbacks may transition to fields after Ready.

Fit selection confirmed a single gold roller among adjacent identical rollers and a single highlighted box rim. The conveyor had 8,000 meshes and 2,000 fields after shader validation. The box scene transitioned to 10,000 fields. The B00–B07 controls also passed in Auto at 1,000 boxes and Faces at 10,000 boxes, including the previous B01 miss.

## Why it improved

- Telos shares definition-local polyline coordinates. It filters face proxies with world bounds and edge groups with a small frustum around the pointer. The segment and triangle tests still choose the hit, preserving depth, overlay priority and stable IDs. Dynamic handles bypass filtering.
- Auto casts once. When a face is under the cursor, the edge grab radius is capped at a quarter of the smaller projected body extent. Edges mode retains the full radius. Helios keeps matching pointer-release precision through Chromium click rounding.
- Helios retains the ordinary scene across topology selections. A separate overlay batch draws hover, face ranges, edge accents and measurement witnesses. A body selection or a changed pose can still rebuild the scene. The tree renders the visible rows and a buffer and scrolls to the selected occurrence.
- Telos reuses field rays when the scene and camera are unchanged. Projected scissors limit each field to its padded bounds without changing the shader interpolation. A field crossing the eye plane retains the full viewport.

The picker still visits the bounds linearly. These synthetic runs establish the interaction target on this machine. Large imported assemblies, sustained orbit, Desktop and large-scene WebGL performance remain unqualified.

## Controls

The planetary gearset returned East.Wheel, face 2, triangle 1101 in CPU, WebGPU and GPU-resident modes. The three grid probes agreed, each with 50 hits. The resident path kept untouched definitions lazy. All 37 Telos tests and 43 Helios viewport and tree tests passed. The 13 targeted browser tests covered field fallback, WebGL part selection, drilling, edge finishes and surface isolation using the local editor without the collaboration server.

## Reproduce

Use the [large assembly recipes](large-assembly-baseline.md) and the production SDK. Build the Telos package before the Helios production build. Run from HeliosCAD.

```powershell
node scripts/benchmark-large-assembly.mjs editor line-10000 0 100 --distributed --inspect-pick
node scripts/benchmark-large-assembly.mjs editor boxes-10000 0 100 --distributed
node scripts/benchmark-large-assembly.mjs editor boxes-10000 0 100 --distributed --edges --inspect-pick
node scripts/benchmark-large-assembly.mjs editor boxes-1000 0 8
node scripts/benchmark-large-assembly.mjs editor boxes-10000 0 8 --faces
node scripts/benchmark-planetary.mjs --aot --telos 1
```

The local evidence is under `artifacts/local/large-assembly/` in Aetheris. The final distributed runs are `l2c-final0.jsonl` (conveyor), `l2c-final1.jsonl` (box edges) and `l2c-final2.jsonl` (box faces). The original element probe replay is `l2c-compare.jsonl`. The browser benchmark fails on a wrong pick. Time thresholds stay out of CI.
