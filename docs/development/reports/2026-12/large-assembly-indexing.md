# Large assemblies after indexing occurrence paths

Follow-up measurements and collision checks are in [L2b • Large assembly interference](large-assembly-interference.md).

**Both 10,000-body sources opened within the original 110-second limit.** Helios completed the conveyor in 97.15 seconds and the box control in 11.47 seconds. Both had timed out with the old compiler. Those censored baseline measurements cannot establish a precise editor speedup. The conveyor is still slow to open and select.

This is a local comparison against the [L0/L1 baseline](large-assembly-baseline.md) on the same Ryzen 7 7700X, RTX 3070 and Chrome workstation. The source bases are Aetheris `b3728366` and Helios `9d6bc947` with the working-tree changes described here. The AOT build retains the base revision in its status bar.

## What changed

- [Assembly compilation](../../../../Aetheris.Kernel.Firmament/Assembly/AssemblyM0Compiler.cs) indexes occurrence paths once. Each solved subassembly remaps its own local endpoints into that tree. Joint and frame references reuse the same mapped occurrence. The remap belongs to one instance of the definition, so two copies can move independently.
- The binder builds child lists by parent and traverses with a queue. Named mates resolve through the interface name at binding time and through the stable interface ID thereafter. Semantic owners resolve at identity separators, and path lookup keeps the private boundary between a published port and its underlying child.
- [Frame lowering](../../../../Aetheris.Kernel.Firmament/Assembly/AssemblyFrameAuthoring.cs) resolves parents by ID and reads generated frames from the current path index. Placement composes explicit transforms in parent-first order, retries unresolved children after mate resolution and indexes the results by occurrence.
- No collision checks, geometry operations or rendering passes were removed. The solid overlap phase still visits all pairs. More complicated networks of mates can require multiple solution passes. These results cover the repeated assemblies in this recipe.

## Native results

Milliseconds from CompileProject through display export. Each pair gives L1 → L2a. The 100 and 1,000 rows compare three cold processes and nine same-session edits per workload. The larger rows are single observations. All measurements use the baseline recipe and thread count. A blank cell means that action wasn't timed in the comparison.

| Workload | Cold | Unchanged | Move | One bolt | Shared | Restore |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Boxes 100 | 1019 → 938 | 72 → 45 | 73 → 39 | | | 67 → 47 |
| Conveyor 100 | 1486 → 1326 | 90 → 58 | 174 → 174 | 202 → 164 | 100 → 64 | 115 → 90 |
| Boxes 1,000 | 1662 → 1038 | 520 → 160 | 557 → 163 | | | 446 → 144 |
| Conveyor 1,000 | 3056 → 1954 | 549 → 210 | 578 → 267 | 565 → 373 | 518 → 208 | 469 → 201 |
| Boxes 3,000 | 4703 → 1493 | 3774 → 444 | 3179 → 380 | | | |
| Conveyor 3,000 | 6749 → 2894 | 3496 → 373 | 3846 → 493 | | | |
| Boxes 10,000 | 33592 → 3174 | | | | | |
| Conveyor 10,000 | 38465 → 6452 | | | | | |

Cold samples in ms were 1027/938/929 and 1347/1313/1326 for boxes and conveyor at 100. At 1,000 they were 1038/1038/1021 and 2157/1954/1944. At 3,000 the fixed-child-matrix controls took 1350/331/231 ms for boxes and 2745/224/307 ms for the conveyor (open, unchanged, move). The unchanged authored conveyor now allocates 337 MB compared with 7,472 MB previously. Its fixed-transform control allocates 251 MB.

### Where time and allocations went

| 10,000 bodies | M0 ms | Solid overlaps ms | Display export ms | Managed allocation GB | Peak working set MB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Boxes | 31227 → 595 | 571 → 585 | 266 → 267 | 74.71 → 1.02 | 395 → 393 |
| Conveyor | 31975 → 506 | 4205 → 3928 | 518 → 449 | 84.71 → 5.56 | 563 → 555 |

The conveyor's M0 phase improved by 63×. End-to-end native time improved by 5.96×. The large reduction in cumulative allocation mainly removes temporary objects. Peak resident memory changed little. On the separate 3,000-box sampled trace (open, repeat and move), time under M0 fell from 9.85 s to 0.49 s and time under InstantiateRelations from 8.91 s to 0.021 s. Sampling is approximate and these inclusive times overlap.

The template and site checks matched across 212 native results, including two rejected overlap inputs. Ten saved display documents also matched the originals after normalizing shader cache-hit and generation-time telemetry. The headline measurements use authored frames. The fixed-transform controls serve only as a diagnostic comparison.

## Production browser

| Bodies | Helios L1, s | Helios L2a, s | WebGL L2a, s |
| --- | ---: | ---: | ---: |
| Boxes 100 | 0.92 | 0.64 | |
| Boxes 1,000 | 2.92 | 1.00 | |
| Boxes 10,000 | >110 | 11.47 | |
| Conveyor 100 | 2.77 | 2.40 | 2.40 |
| Conveyor 1,000 | 13.30 | 10.56 | 10.50 |
| Conveyor 10,000 | >110 | 97.15 | |

WebGL is a fallback open check, using the backend marker, camera and hierarchy count. There was no WebGL selection test. The 1,000-body Auto check still chose edge 7 on box B00 instead of its requested top face. Faces mode hit B00 through B04 and then missed B05, reproducing the second baseline failure. The conveyor passed all eight Auto selections at 100 and 1,000. The median at 1,000 was 172 ms, above the proposed 100 ms interaction goal. The separate Faces-only pass on the same eight rollers had a 90 ms median. Single samples per editor configuration do not establish that selection changed due to indexing.

The production AOT editor started from a ready local workspace at 1600 × 960, DPR 1. Each workload used a fresh browser. Times start before file input and include the Ready state, the check for all visible bodies and two animation frames. The editor uses its default shaded view with edges. See the [baseline measurement definitions](large-assembly-baseline.md#production-browser).

The large conveyor showed eight definitions, 100 cells, a root and all 10,000 part occurrences. There were 8,400 meshes, 1,600 fields and 51,200 edge records. The UI reported no problems. The longest observed main-thread task was 4.06 s. After switching to Top, all eight clicks selected face 3 on the intended R0Tube through R7Tube in M0000. Latencies were 2016, 1891, 1894, 1774, 1645, 1632, 1640 and 1668 ms. Eight clicks give a median of 1.72 s and are insufficient to establish a reliable p95.

The 10,000-box control displayed 10,000 meshes and 120,000 edges. It opened successfully but the subsequent selection test failed. In Faces mode, B00 took 745 ms and the B01 click selected nothing. This happened at whole-assembly fit, with each 20 mm box only a few pixels wide. The longest observed main-thread task was 7.07 s. Investigate pointer rounding and the editor update path separately from compiler performance.

### WASM worker

Separate SDK profile on the production AOT worker using triangle meshes. Each workload runs once. Compile excludes worker startup. Edit cells show worker update / time including scene adaptation and a GPU queue fence, in ms. These costs differ from a click in Helios.

| Bodies | Boot | Compile | M0 | Overlap | Unchanged | Move | One bolt | Shared | Restore |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 611 | 2802 | 7.5 | 1019 | 117 / 129 | 986 / 998 | 1066 / 1079 | 123 / 135 | 158 / 170 |
| 1,000 | 617 | 10718 | 49 | 8785 | 496 / 557 | 1386 / 1440 | 1502 / 1559 | 504 / 561 | 534 / 590 |
| 10,000 | 617 | 90808 | 573 | 86612 | | | | | |

At 1,000, compilation fell from 13.24 s to 10.72 s. The M0 phase dropped from 1.59 s to 49 ms. Overlap checking consumed 82% of the new compile. An unchanged update fell from 2.16 s to 0.50 s and a module move from 3.26 s to 1.39 s. The 100 and 1,000 runs both transferred 412,464 buffer bytes. Transport took 2.1 and 7 ms respectively, excluding worker initialization. Buffer size excludes structured-clone objects.

At 10,000, solid overlap checking used **86.61 of 90.81 seconds** in the standalone SDK compile (95.4%). The worker reported 78 ms transport for the same transferable buffer size. This is a separate run with forced meshes. Subtracting its time from the editor result would mix runs and display modes.

## Display control

Replayed each saved native packet through the same WebGPU mesh path. Shaded runs precede shaded with edges. Each conveyor pass spans 20 seconds of orbit. Box passes span two seconds. CPU pick timings are for direct face queries in the close view. Ready includes setup and the first GPU fence, excluding packet conversion. Times are milliseconds.

| Conveyor | Edges | Draws | Convert once | Setup | Ready | Orbit p95 / max | Pick p95 / max |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | off | 8 | 3.4 | 3.3 | 44.5 | 8.1 / 13.5 | 0.4 / 4.9 |
| 100 | on | 9 | | 5.0 | 34.3 | 8.1 / 8.7 | 0.3 / 0.3 |
| 1,000 | off | 8 | 28.9 | 9.3 | 53.4 | 8.1 / 8.9 | 0.3 / 14.5 |
| 1,000 | on | 9 | | 21.7 | 55.7 | 8.1 / 12.4 | 0.4 / 0.7 |
| 10,000 | off | 8 | 267.7 | 51.9 | 103.4 | 8.1 / 8.7 | 1.2 / 131.9 |
| 10,000 | on | 9 | | 179.3 | 261.0 | 8.5 / 16.5 | 1.9 / 4.0 |

All 1,200 scripted hits and 12 empty rays passed. Zooming into M0000 culled 9,861 of 10,000 conveyor bodies. Boxes used one or two draws with p95 intervals from 8.1 to 8.4 ms. At 10,000 boxes conversion took 24 ms and the edge pass took 177 ms to queue completion. The smallest controls moved from a 7.0 ms frame cadence to about 8.1 ms. Browser scheduling and refresh affect these intervals. The compiler changes provide no evidence of a renderer speedup. The 132 ms outlier on a direct face pick and the much longer editor Auto clicks warrant separate investigation.

## Correctness and limits

- `python scripts/test-lane.py affected --include-slow --jobs 2` passed all 2,510 tests in 14 projects. These included 878 Firmament assembly tests and 788 CLI tests. The [new regression](../../../../Aetheris.Kernel.Firmament.Tests/Assembly/ArticulatedSubassemblyTests.cs) uses two occurrences named First and FirstCopy. It checks distinct local joints, generated placement frames and a refusal for crossing into the second copy's private child. The release lane was outside this baseline comparison.
- The CLI admitted the generated 100-body conveyor. Serial and default native checks exercised a tangent, a deliberate 1 mm interference, restoration, single and shared edits, and fresh-session equivalence.
- One separate native edit pass on the 10,000-body conveyor reused all eight definitions for the placement change. Creating an independent bolt rebuilt one definition and yielded nine. Switching all 3,200 bolts to the already-built tall version yielded eight. This pass was run while the AOT compiler was still active. It served as a correctness check and is excluded from the timing comparison.
- The planetary control completed CPU, WebGPU and GPU-resident modes with the same East wheel face and triangle in each.
- Only the local production browser build and native kernel were exercised. The desktop shell and hosted Sites preview were unchanged.

## Next priority

Measure and reduce repeated work in [AssemblySolidOverlap](../../../../Aetheris.Kernel.Firmament/Assembly/AssemblySolidOverlap.cs). At 10,000 bodies it takes 3.93 s natively and 86.61 s in WASM. The previous display-bounds analysis found 7,200 candidates in only eight translated configurations. First count actual kernel candidates and test reuse for common translations with identical geometry, fit allowances and tolerance. Reconstruct each witness on the correct pair and compare to the uncached result. A changed relative pose or clearance must still trigger a new check. The 1.72 s median Auto click calls for separate selection work.

## How to repeat the comparison

Use the [baseline recipe and commands](large-assembly-baseline.md#reproduction). After completing the native suite on the old code, preserve the evidence before running on the new code. The comparison verifies each input hash, geometry hash, refusal and structural count, plus the saved display documents after normalizing shader timing and cache hits.

```powershell
# In Aetheris, before changing the compiler
python -B scripts/large-assembly/summary.py --save artifacts/local/large-assembly/before
# Rebuild the measurement process and repeat all native runs, including ASSEMBLY_PACKET=1
python -B scripts/large-assembly/summary.py --compare artifacts/local/large-assembly/before
```

Rebuild the production SDK and editor in HeliosCAD. The two capacity probes below preserve the original 110-second scene check. The optional flag continues observing for up to 240 seconds and reports a late build separately. The open event and later selection checks are independent. A failed pick makes the command exit nonzero even if the open succeeded.

```powershell
node scripts/benchmark-large-assembly.mjs editor line-10000 0 8 --observe-late
node scripts/benchmark-large-assembly.mjs editor boxes-10000 0 3 --faces --observe-late
node scripts/benchmark-large-assembly.mjs sdk line-10000 0 1 --observe-late
node scripts/benchmark-planetary.mjs --aot --telos 1
```
