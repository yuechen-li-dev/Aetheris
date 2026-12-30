# L3b · Inspect a STEP assembly while it loads

The [three L3 files](large-assembly-step.md) all opened for inspection in Helios. The printer had 560 selectable outlines in about five seconds. Generating the last mesh still took over eight minutes. The benefit is early access to the machine and a way to ask for a specific part first.

The [L3c follow-up](large-assembly-workers.md) measures parallel loading and selection during long-running work.

## Browser measurements

Local production AOT WASM, Chrome with WebGPU, 1440 × 900. The editor had already started. Times begin at file selection. These are single runs with some concurrent work. The harness polls the UI every 150 ms and takes screenshots. It measures scene submission and UI progress, without a GPU completion fence.

| File | Dialog | Outlines | First shading | Queue drained | Solid instances shaded | Incomplete definitions |
|---|---:|---:|---:|---:|---:|---:|
| CORE One | 58 ms | 5.16 s | 5.57 s | 492.92 s | 560/560 | 18 of 193 |
| SO101 | 58 ms | 2.46 s | 4.72 s | 109.37 s | 266/266 | 9 of 90 solid definitions |
| Raspberry Pi 4 | 59 ms | 4.33 s | 6.29 s | 74.03 s | 89/89 | 0 of 89 |

The arm also has 12 placements with no solid. All appear under **Gaps**. Standalone surface models are omitted, one each for the printer and arm and 1,978 for the Pi. Partial meshes retain the IDs of the faces missing from the preview. A shaded instance may still lack faces. None of these counts qualify assembly fit, interference, editable import or manufacturing geometry.

## Experiments and choices

* **Draw the structure first.** One worker reads the original file, resolves placements and walks the topology for up to 4,096 edge chords per definition. Each chord is independent. Closed edges can have coincident endpoints, and curved edges appear straight. These blue navigation aids support picking but never supply measurement points. This avoids building the printer's 297 MB editable project to look at it.
* **Stream definitions.** Materialize the original BRep per requested solid, use the existing partial display mesher, and replace every occurrence of that definition together. Fit once. The camera stays put when geometry arrives. Closing terminates the worker and preserves the editor. Editable import starts separately with its usual checks.
* **Spend the first seconds on visible area.** The table above used a length-based queue that put door seals and rods first. A second startup probe used the sum of the three projected box areas times the square root of the copy count (capped at 16 copies), divided by face count. It showed outlines at 4.81 s, a shaded door at 5.54 s and eight shaded instances including the broad exterior panels at 10.03 s. This is a coverage heuristic. The full printer timing belongs to the first queue.
* **Let the user override the order.** In a separate production run, pause after the first door, select the front lower rail, isolate and resume. The requested rail was next and shaded in 416 ms. Pause and reprioritization take effect between parts. Closing cancels even during a long operation.
* **Batch redraws.** Present the first result and requested part immediately. Coalesce background paints at about 300 ms and pack edge segments into shared typed arrays. Replaying the Pi with these changes took 4.86 s to outlines, 6.83 s to shading and 74.99 s overall with 89 solids and zero unmeshed faces. No throughput gain is established.

## Replay

Keep supplier files and screenshots local. From HeliosCAD with the sibling Aetheris changes and dependencies installed, run the following with fresh output names.

```powershell
npm run sdk:install:production
npm run build
node scripts/benchmark-step-review.mjs "$HOME/Downloads/core_one_assembly.step" printer-review 900
node scripts/benchmark-step-review.mjs "$HOME/Downloads/SO101 Assembly.step" arm-review 300
node scripts/benchmark-step-review.mjs "$HOME/Downloads/raspberry_pi_4_model_b.step" pi-review 300
```

The browser uses the existing 64 MiB input limit and tries inspection at 8 MiB. Single solids continue into editing. The viewer needs WebGPU. The next bottleneck is a long individual import or mesh job. Some definitions occupied the worker for tens of seconds despite the display mesher's soft budget. Instrument import, meshing and packet transfer separately before choosing preemption or a second worker.
