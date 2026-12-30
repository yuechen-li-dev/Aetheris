# L3d · STEP face work and visibility

## What runs where

The loader still needs to read the assembly graph to discover placements. Helios uses that index to draw the edge chords. Telos already culled draw calls, but that happened after the loader had recovered the surfaces, built triangles and transferred them to the renderer.

In the read-only viewer, the scheduler now projects padded local chord boxes for pending definitions with at least eight definitions in the queue. After the opaque pass, WebGPU tests each screen rectangle at its nearest depth without writing color or depth. Only a visibility result per occurrence comes back asynchronously. Overlays, blue outlines and pending parts cannot hide another part. Any visible occurrence wakes the whole definition. Near-plane ambiguity, absent outlines or unavailable depth queries leave work eligible. Off-screen boxes can sleep without a GPU query. Active work is allowed to finish.

This is a scheduling heuristic. Endpoints can underestimate a curved extent. Orbit, pan, zoom and changing isolation trigger fresh checks. A pick bypasses deferral and **Load all parts** drains the queue. The viewer distinguishes a loaded view from a fully processed file. No visibility decision affects editable import, collision detection or exports.

In the native kernel, STEP allocates shared vertices, edges, surfaces and identifiers in source order. Once those are stable, independent coedge traces are solved in parallel on large batches and committed in order. Existing missing-pcurve recovery already used KernelParallel. Partial display tessellation batches bodies of 64 or more faces under one bounded wait. Workers publish only completed patches. One coordinator orders diagnostics, samples shared edges and conforms sibling faces together. No worker independently finishes a fragment of a shell.

Browser WASM workers still own independent heaps and process whole definitions. Splitting a solid among them would require moving the shared topology and edge authority as well. The spline speedup there comes from reusing identical 513-point scan grids within a trace. Each nearest-point refinement still runs independently with the same arithmetic and tolerance.

## GPU admission and parity

The actual PlanPrism predicate accepted **0/372** materializable STEP definitions (89 Pi, 90 arm, 193 printer). It requires a compatible unmodified extrusion with analytic rails. Do not switch on prism tessellation based on assembly size. Use GPU depth for scheduling and retain the existing GPU path for qualifying authored geometry.

The L3c single-thread and L3d eight-thread packet runs produced identical SHA-256 geometry fingerprints for every definition. They include positions, normals, indices, face ranges and edge polylines. The five-minute diagnostic budget isolates geometry from wall-clock cutoffs. Definition triangle totals were 143,665 (Pi), 1,123,666 (arm) and 6,576,060 (printer). Missing face ranges were 0, 24 and 27 respectively. These are comparisons to the previous implementation, not a new watertightness certification. The browser uses its usual 15-second per-body mesh budget.

## Helios production replay

Chrome, WebGPU, production AOT, 1440 by 900, same three inputs and priority pick as [L3c](large-assembly-workers.md). These are single runs including polling and screenshots. The last column includes clicking **Load all parts** after waiting for the first view to finish.

| Assembly | L3c full | First shading | L3d current view | Definitions deferred | Placements deferred | L3d full after view |
|---|---:|---:|---:|---:|---:|---:|
| Raspberry Pi 4 | 26.96 s | 6.14 s | 19.11 s | 5/89 | 5/89 | 19.33 s |
| SO101 | 23.02 s | 5.63 s | 22.92 s | 17/90 | 35/266 | 23.93 s |
| CORE One | 84.20 s | 5.28 s | 59.78 s | 80/193 | 193/560 | 108.40 s |

The printer profile selected while two covers were still loading was ready in 698 ms. Across all three assemblies, every valid definition went through the packet path. The Pi omitted 1,978 standalone surface models. SO101 still reported 12 leaves with no solid and 24 missing faces in nine parts. The printer omitted one standalone surface model and reported 42 missing faces in 18 parts at completion (11 missing faces in eight parts in the initial view). L3c had 52 missing printer faces. The count depends on timeouts, so this change is not evidence of a trim fix.

To check for obvious false occlusion, compare the view and finish PNGs on the same fixed camera, RGB channels, x in [334,1420), y in [105,815). The maximum absolute channel changes were 4, 3 and 2 out of 255 for Pi, arm and printer respectively. This is evidence for these three views only. An additional browser fixture hides 32 smaller copies behind an opaque plate and checks a list pick, orbit and full drain.

The printer illustrates a cost of doing less work. Expensive hidden screws enter the queue late if full processing is requested only after the visible jobs finish. For a quick inspection, leave the viewer on automatic loading. For a full-file review, choose **Load all parts** when it appears.

A separate CORE One replay chose **Load all parts** as soon as the button appeared (5.08 s). It completed in **78.22 s**, including the profile pick (759 ms). That run showed 52 missing faces in 18 partially shaded parts, the same as L3c. This avoids giving the last few expensive components a minute-long head start penalty. None of these browser timings isolate a single cause.

## Native hotspot comparison

One high-cost packet per assembly, fresh .NET 10 Release process per sample on the Ryzen 7 7700X. Timed packet import and preview mesh only, excluding file indexing, packet creation, GPU eligibility probe and hashing. One isolated run per cell after the AOT build and browser runs finished. L3c already parallelized missing-pcurve recovery. The 1-thread column disables that too.

| Definition | Faces | L3c 8 threads | L3d 1 thread | L3d 8 threads | L3d 8 import + mesh |
|---|---:|---:|---:|---:|---:|
| Pi Body 10 | 1086 | 6.41 s | 4.90 s | 4.30 s | 3.90 + 0.39 s |
| SO101 GE_27 | 444 | 5.81 s | 6.39 s | 4.71 s | 2.35 + 2.36 s |
| CORE One XBUDDYBOX-COVER_LIBOVOLN_X_DD_1 | 860 | 10.83 s | 13.81 s | 9.42 s | 6.99 + 2.43 s |

There is no linear scaling here. Import still dominates the Pi and the cover. To parallelize inside a browser definition, the next useful boundary would be compact read-only edge and surface data with one coordinator for topology and seam reconciliation. Reparsing an entire STEP closure for each face would duplicate the most expensive stage.

## Replay

Use the same local downloads as L3c. Keep supplier inputs and generated JSONL out of Git. The optional third argument to step-faces is a part name substring. Compare by definition ID and digest.

```powershell
# Aetheris
$bin = "artifacts/local/large-assembly/faces-verify"
dotnet build scripts/large-assembly/step-faces.cs -c Release -o $bin
dotnet "$bin/step-faces.dll" "$HOME/Downloads/raspberry_pi_4_model_b.step" 1
dotnet "$bin/step-faces.dll" "$HOME/Downloads/raspberry_pi_4_model_b.step" 8

# HeliosCAD after building the SDK, Telos and production web application
node scripts/benchmark-step-review.mjs "$HOME/Downloads/raspberry_pi_4_model_b.step" pi-view 300
node scripts/benchmark-step-review.mjs "$HOME/Downloads/SO101 Assembly.step" arm-view 300
node scripts/benchmark-step-review.mjs "$HOME/Downloads/core_one_assembly.step" printer-view 400 Profil
$env:HELIOS_STEP_LOAD_ALL = "1"
node scripts/benchmark-step-review.mjs "$HOME/Downloads/core_one_assembly.step" printer-eager 400 Profil
```
