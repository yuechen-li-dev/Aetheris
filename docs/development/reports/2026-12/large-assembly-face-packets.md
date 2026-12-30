# L3e · Sending STEP faces to idle browser workers

## Which work moves

Helios still assigns whole visible definitions first. Once the queue contains only deferred definitions, a worker finishing import of a large solid can borrow idle background workers. Neither the source document worker nor the lane reserved for clicks is lent out. An idle worker is marked as assisting until the owner has collected all replies. No extra WASM runtimes start for this feature.

The owner materializes the BRep once. Each helper gets a transferable binary snapshot of the existing geometry columns, with the same surface, trim, edge, coedge and vertex identities. The cylinder trim classifier can follow a twin to its neighbouring face, so sending isolated fragments would change its answer. Each helper needs a copy of the full geometry, even when it meshes only a subset. No STEP text, import reports or editable document are replicated in this step.

Sorted face IDs are striped across lanes. Raw patches and diagnostics return under a single-use job ID. The owner checks the partition, face IDs and index ranges, sorts the results, then samples shared edges, conforms the mesh and packs the result once. A rejected batch drains the other requests and retries serially from the retained body. The 15 s bounded preview budget applies per lane during patch work. A timed-out face remains a reported gap. This is a viewer optimization only.

## Correctness

The native diagnostic forced three stripes on every indexed solid, processed them sequentially and accepted replies in reverse order. Compared with the [L3d serial reference](large-assembly-face-visibility.md), all 372 fingerprints matched across positions, normals, indices, face ranges and edge polylines. This checks equivalence, including existing missing faces. It does not establish that the input solids are watertight.

| Assembly | Matching definitions | Data moved if every job split three ways |
|---|---:|---:|
| Raspberry Pi 4 | 89/89 | 35.93 MB |
| SO101 | 90/90 | 127.50 MB |
| CORE One | 193/193 | 394.94 MB |

Byte counts sum outbound snapshots and inbound patches. They exclude serialization copies inside WASM and the ordinary final mesh transfer.

## Individual components in Chrome

One production AOT run in 1, 2, 3 worker order per part. The same STEP packet is imported on the same owner each time, with two peers already initialized. Timings below start **after import**, include snapshot encoding, transfer, patch work and publication, and end when the page receives the definition. The last column is the portion after all three lanes have returned their patches. It includes seam reconciliation, flat-face processing, packing and the return to JS. It is not a measurement of seam cost alone.

| Solid | Triangles | 1 worker | 2 workers | 3 workers | Final stage at 3 |
|---|---:|---:|---:|---:|---:|
| Pi Body 10 | 21,757 | 1.558 s | 1.249 s | 1.092 s | 0.555 s |
| SO101 GE_27 | 360,604 | 9.705 s | 8.511 s | 8.029 s | 6.022 s |
| CORE One xBuddy cover | 219,706 | 19.196 s | 15.266 s | 13.365 s | 9.672 s |

All three browser fingerprints matched across lane counts. No selected part had missing faces. The three-way exchanges moved 5.54, 15.00 and 16.47 MB respectively. The cover's snapshot took 47 ms to encode and its slowest peer took 3.64 s. The serial import still took 12.8–14.0 s on the Pi component, 6.5–7.1 s on the arm and 21.7–25.2 s on the cover. Run order and warm-up can affect these single samples. Use two or more rounds to alternate order. Native and browser math can yield different triangle counts, so compare within each runtime.

## End-to-end production replay

Chrome, WebGPU, 1440 × 900. Each replay uses the file picker and waits for the current view before clicking **Load all parts**. The printer run additionally selects a waiting profile while other jobs are active. Both variants use the same new AOT runtime. The control build loads only `src/viewport/stepWorkers.ts` from HeliosCAD commit `0a953d1` via a Vite pre-load hook. This keeps the earlier whole-definition scheduling policy. No input-specific policy is in the app.

| Assembly | First shading with sharing | Control view | Shared view | Control full | Shared full | Split jobs | MB moved | Missing faces control → shared |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Raspberry Pi 4 | 7.44 s | 22.27 s | 23.13 s | 22.54 s | 23.38 s | 1 | 5.54 | 0 → 0 |
| SO101 | 6.60 s | 27.46 s | 27.11 s | 28.65 s | 28.28 s | 3 | 11.72 | 24 → 24 |
| CORE One | 5.88 s | 73.51 s | 71.44 s | 119.91 s | 116.79 s | 3 | 64.28 | 52 → 41 |

One replay per variant. The first view can defer slightly different sets of definitions as depth results arrive. Previous L3d full runs on the earlier build took 19.33, 23.93 and 108.40 s respectively. The same-build control is more useful here. The Pi was slower with sharing and the arm improved slightly and the printer finished 3.12 s sooner while reporting 11 fewer missing faces. These results do not establish a general assembly speedup.

In Helios a definition needs at least 64 faces and a pool of at least three workers to try sharing. Only seven jobs used a helper. No worker or packet fallback occurred. The app kept 6, 34 and 194 placements deferred in the initial views and eventually shaded 89, 266 and 560. The priority profile completed in 1.19 s (control 1.10 s) while another printer part remained busy. Across the three before/after captures, one pixel changed by more than five levels in any RGB channel in the 1,086 × 710 viewport crop. That checks the sampled camera only.

The Pi still excludes 1,978 standalone surface models. The arm reports 12 leaves without a solid and nine partial parts. The printer excludes one standalone surface model and has 18 partial parts. Timeout-related missing faces vary with scheduling. Do not treat a shaded placement as proof of complete geometry.

## Where to spend the next profiling pass

Measure the import-side trace and pcurve recovery independently from the final edge conformity, flat-face subdivision and packing costs. The cover spent more time on either import or finalization than on all three face lanes together. Further increasing worker count would also replicate more topology. Keep whole definitions first and share face work only with spare capacity.

## Reproduce

Use the same local files as L3d. The input files are outside both repositories. Run the native check from Aetheris and the Chrome tests from HeliosCAD with matching production SDK and web builds.

```powershell
$bin = "artifacts/local/large-assembly/faces"
dotnet build scripts/large-assembly/step-faces.cs -c Release -o $bin
$env:STEP_FACE_LANES = "3"
dotnet "$bin/step-faces.dll" "$HOME/Downloads/raspberry_pi_4_model_b.step" 1
Remove-Item Env:STEP_FACE_LANES

# In HeliosCAD. The numbers are solid entity IDs for these specific files.
node scripts/benchmark-step-faces.mjs "$HOME/Downloads/raspberry_pi_4_model_b.step" 106936 1
node scripts/benchmark-step-faces.mjs "$HOME/Downloads/SO101 Assembly.step" 2500 1
node scripts/benchmark-step-faces.mjs "$HOME/Downloads/core_one_assembly.step" 19415 1
node scripts/benchmark-step-review.mjs "$HOME/Downloads/raspberry_pi_4_model_b.step" pi-l3e 400
node scripts/benchmark-step-review.mjs "$HOME/Downloads/SO101 Assembly.step" arm-l3e 400
node scripts/benchmark-step-review.mjs "$HOME/Downloads/core_one_assembly.step" printer-l3e 400 Profil
```
