# L3c · Parallel STEP inspection

The unit of work is a **distinct solid definition**. All occurrences of a definition reuse its geometry. The assembly graph owns placements. Dependency resolution, transforms, interference checks and publication of the finished project still have ordering requirements.

## Scheduling

The original [L3b viewer](large-assembly-step-inspection.md) could reorder pending work. A single synchronous WASM call blocked a selection until that part finished. The new scheduler lets a click overtake running jobs without discarding their work. The visible queue takes the most prominent quarter of the assembly in estimated area order. Other queues start with high face counts. Idle workers steal from the longest pending queue. The coordinator removes a definition from the pending set before dispatch and verifies the returned identity. Multiple instances and repeated clicks share a job.

Each browser worker runs a separate WASM heap. A prototype parsed the entire printer into four background workers and one reserved worker. It took 122.3 seconds with 18 partial definitions. A Chrome renderer sample reached 10,029 MiB private memory. That implementation was discarded.

The retained implementation keeps one parsed document and sends only the selected solid's transitive entity closure per job. The index preserves normalized lengths, source accuracy, angle scale, identity and shared pcurve references. Only one packet is being prepared at any time. The coordinator can accept a new selection after the current packet. A worker refusal is checked on the full index. A crashed helper returns its job to the queue and retires. The index worker remains available for serial fallback.

On a capable desktop the cap is seven background workers plus one interactive worker. Small documents and constrained machines use a smaller pool or a single worker. A second click while the reserve is busy takes the next free worker. Pause drains active jobs and Close terminates the workers. The approach borrows the stream identity, duplicate handling and terminal state rules from Dominatus. Its .NET channel registry is tied to ordered LLM chunks and cannot interrupt a browser WASM call.

## Native control

Ryzen 7 7700X, eight physical cores. The native harness measured exact import and STEP re-export of all available solid definitions after indexing. Independent runs in the same process, increasing degree, with concurrent build activity. These timings illustrate scheduling behavior and include warmup effects. They are unsuitable for inferring a universal scaling curve.

| Model | Definitions | 1 thread | 2 | 4 | 8 | 8, isolated packet replay |
|---|---:|---:|---:|---:|---:|---:|
| CORE One | 193 | 83.48 s | 42.24 s | 32.52 s | 29.34 s | 44.88 s |
| SO101 | 90 | 18.18 s | 8.45 s | 7.02 s | 4.66 s | 8.80 s |
| Pi 4 | 89 | 13.19 s | 4.91 s | 4.72 s | 4.64 s | 5.92 s |

Every degree and the isolated replay matched the SHA-256 of every serial re-export. This checks transport and scheduling fidelity against the existing importer. The [independent FreeCAD comparison](large-assembly-step.md) still governs external accuracy.

Native assembly import shares the parsed document across independent definitions through KernelParallel. It commits definitions and reports failures in source order. Diagnostic collectors, single-thread configurations and small jobs stay serial. The browser uses the separate inspection path above.

In a separate replay of the actual native `ImportForWorkspace` path, the printer took 85.37 s at one thread and 23.61 s at eight. Both emitted 556 definitions including groups and 924 occurrences. The occurrence graph, names of placed items, definition IDs, available geometry fingerprints and per-definition face and vertex counts produced the same combined SHA-256. Some of the single-thread run overlapped the browser benchmark.

## Production browser replay

Chrome with WebGPU and the production WASM SDK. Same local inputs as L3b, editor open before selecting each file, UI polled at 150 ms intervals. Times are for individual replays, including the cost of opening the worker pool and capturing screenshots. A single display mesh may stand for many placements. A shaded solid can have missing faces.

| File | L3b total | Outlines | First shading | L3c total | Speedup | Stolen jobs | Busy fraction | Private MiB |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| CORE One | 492.92 s | 4.00 s | 5.19 s | 84.20 s | 5.85× | 43 | 84.9% | 6,768 |
| SO101 | 109.37 s | 1.95 s | 5.62 s | 23.02 s | 4.75× | 24 | 75.2% | 3,864 |
| Pi 4 | 74.98 s | 3.70 s | 6.21 s | 26.96 s | 2.78× | 25 | 44.3% | 4,704 |

Busy fraction is the sum of observed mesh-request durations over the seven background workers divided by their combined wall time from scheduler start to queue drain. It includes response transport and excludes the interactive reserve. OS CPU utilization is a different measure. Private memory is the largest sampled private byte count of a Chrome process during that replay, sampled every two seconds. It includes the editor and display, and misses spikes between samples.

The first packet-based pool opened all helpers after indexing. That run drained the printer in 78.68 s, the arm in 23.14 s and the Pi in 26.53 s. The table uses the final build, which prioritizes early interaction. It first shaded the printer, arm and Pi at 6.11, 6.37 and 7.72 s. Starting one worker during indexing on inputs of at least 16 MiB improved all three. The arm still took longer to first shading than L3b (4.72 s). In the printer replay, a click on the pending lower front profile reached ready in 796 ms while the front case was still loading. The first packet-based pool measured 973 ms on the same probe. The timing includes the click and UI updates. All three runs finished without a direct-import fallback.

The printer showed 560 solid placements with 18 partially meshed definitions. The arm showed 266 with nine partial definitions plus 12 missing placements. The Pi showed 89 with no unmeshed solid faces. The surface-only omissions documented for L3b remain. Keep the time to first usable geometry, click latency, queue drain and fidelity checks separate.

The Pi exposes the remaining limit. A single definition occupied one worker for over 21 seconds. Once the other queues drain, stealing cannot split that job. Profile that solid before increasing the pool cap. The memory required by multiple WASM runtimes is still substantial.

## Local replay

Build the SDK and Helios as in L3b. Use new names under the ignored artifacts directory. The optional fourth argument selects a waiting matching row while other jobs run. The probe requires an earlier long-running row to remain active after the selection is ready.

```powershell
# HeliosCAD
node scripts/benchmark-step-review.mjs "$HOME/Downloads/core_one_assembly.step" printer 400 Profil
node scripts/benchmark-step-review.mjs "$HOME/Downloads/SO101 Assembly.step" arm 300
node scripts/benchmark-step-review.mjs "$HOME/Downloads/raspberry_pi_4_model_b.step" pi 300

# Aetheris
$bin = "artifacts/local/large-assembly/worker-check"
dotnet build scripts/large-assembly/step-workers.cs -c Release -o $bin
dotnet "$bin/step-workers.dll" "$HOME/Downloads/core_one_assembly.step" 1 2 4 8
# Set AETHERIS_THREADS in the benchmark process for the workspace comparison.
dotnet "$bin/step-workers.dll" "$HOME/Downloads/core_one_assembly.step" --workspace
```
