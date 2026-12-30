# Large assemblies · L0 and L1

For the follow-up with the same inputs, see [large assemblies after indexing occurrence paths](large-assembly-indexing.md).

**Measured 29 December 2026.** See the [plan](../../proposals/large-assembly-performance.md). Aetheris `b3728366a3d2` includes Telos `ecece8b0` plus a report correction. Helios `9d6bc947d736` pins `ecece8b0`. The SDK, Telos, editor and native runner were built locally from those sources. No performance changes were made.

**Bottom line.** The first viewport bottleneck is selection. The 1,000-body editor takes 13.3 s to open and 217 ms for a median Auto click. At 10,000 the native build finishes in 38.5 s, while the full editor exceeds 110 s. Once the native geometry is available, Telos draws all 10,000 in nine draws with edges at 13.9 ms p95 frame interval. Prioritize relationship lookup for rebuilds, repeated contact checks for cold opens, then edge selection.

## Workload and controls

Each 100-body cell has eight rollers, each modeled as a tube, shaft, two simplified bearings, two supports with bores, two collars and four bolt heads. Two rails and two ties complete the cell. These are display and assembly workloads, with simplified interfaces. There is no claim about the mechanical performance of the conveyor. At 10,000 bodies a 28,020-byte Firmament source expands to 100 cells containing 3,200 copies of one bolt. The eight definitions store 7,484 triangles in total. Rendering all 10,000 occurrences entails 12,865,600 triangles and 51,200 edge records. A box control uses the same hierarchy and placement count with one simple definition.

The native harness checks the input digest, all leaf paths, unique IDs, full transform matrices, sharing in both directions and nonempty geometry outside the timed region. The 100-body controls include touching boxes, a known 1 mm overlap between B00 and B01, recovery, and fresh-session comparisons of valid geometry hashes and display documents. The latter normalize shader cache hits and generation times only. All controls passed, with matching geometry hashes and rejection codes at one thread and the default 16. The independent bolt changes one of 32 heads from 8 to 10 mm and introduces a ninth definition. The shared edit restores eight definitions. Independent and shared refer to scope, not runtime isolation.

## Native results

Release .NET 10 on Windows, Ryzen 7 7700X, 16 logical processors, 32 GB RAM, Balanced power mode. The table gives milliseconds from CompileProject through ExportDisplayMesh. Source I/O, manifest validation and packet serialization are excluded. The first four rows use three fresh processes. Edit values are medians from nine sessions, three per process. Larger diagnostic runs are single observations. Memory columns denote cumulative managed allocations during the cold operation and maximum process working set observed at the cold sample, both in decimal MB. These quantities differ substantially.

| Workload | Cold samples | Median cold | Unchanged | Move | One bolt | All bolts | Restore | Allocated MB | Peak MB |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Boxes 100 | 1059, 1019, 974 | 1019 | 72 | 73 | | | 67 | 64 | 117 |
| Rollers 100 | 1486, 1483, 1601 | 1486 | 90 | 174 | 202 | 100 | 115 | 179 | 148 |
| Boxes 1,000 | 1692, 1573, 1662 | 1662 | 520 | 557 | | | 446 | 848 | 141 |
| Rollers 1,000 | 2822, 3056, 3109 | 3056 | 549 | 578 | 565 | 518 | 469 | 1421 | 193 |
| Boxes 10,000 | 33592 | 33592 | | | | | | 74711 | 395 |
| Rollers 10,000 | 38465 | 38465 | | | | | | 84708 | 563 |

The sequence is cumulative. Moving M0000 adds 10 mm along X. The independent edit also restores the original position. The shared edit reuses the tall definition just built. A restore resubmits the base document. These figures include full validation. They do not measure when an optimistic preview could be shown.

### Where the time went

Selected inclusive timings in ms. These are independent measurements within a run, with additional work omitted. Per-phase medians need not sum to the median total. The interference and overlap checks have different coverage.

| Cold open | Parse | Assembly M0 | Place bodies | Convex interference | Solid overlaps | Display export |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Boxes 1,000 | 280 | 484 | 12 | 19 | 74 | 235 |
| Rollers 1,000 | 257 | 507 | 10 | 10 | 1169 | 479 |
| Boxes 10,000 | 278 | 31227 | 168 | 89 | 571 | 266 |
| Rollers 10,000 | 348 | 31975 | 86 | 21 | 4205 | 518 |

The [relation expander](../../../../Aetheris.Kernel.Firmament/Assembly/AssemblyM0Compiler.cs#L182) reconstructs each target path and runs `instances.Single(i => i.Path.ToString() == target.ToString())`. Each resolution scans the full array, even after a match. Both strings are computed per candidate. A sampled-thread-time trace of 3,000 boxes over open, repeat and move found 8.91 of 9.85 sampled seconds under M0 inside `InstantiateRelations`, with 6.40 seconds under string joins within M0. These inclusive times overlap.

For a controlled comparison, replace only the child frame declarations with equivalent `Placement ImportedOccurrence` matrices. This removes some authoring semantics and keeps each site, transform and geometry count. A single unchanged rebuild produced the following.

| 3,000 bodies | Total ms | Assembly M0 ms | Allocated MB |
| --- | ---: | ---: | ---: |
| Boxes, authored | 3774 | 3232 | 6862 |
| Boxes, fixed child matrices | 675 | 411 | 227 |
| Rollers, authored | 3496 | 3223 | 7472 |
| Rollers, fixed child matrices | 543 | 332 | 346 |

The 1,000-body cold conveyor spends more time in [solid overlap](../../../../Aetheris.Kernel.Firmament/Assembly/AssemblySolidOverlap.cs) than in M0. Warm unchanged builds reuse the geometry, dropping the overlap phase to 33 ms while M0 still takes 443 ms. The primary edit bottleneck and the primary cold-open bottleneck at this size differ. The compiler reported no unchecked overlaps. This is a coverage check. It cannot establish that the parts are free of all possible interference.

## Display replay

Chrome 159.0.8154.107, WebGPU on NVIDIA Ampere (hardware, RTX 3070, driver 32.0.16.1088). The native display packet is loaded from disk into a 1280 × 720 canvas at DPR 1. The SDK adapter receives triangles with CIR display disabled. Conversion includes preparing edge data once. Shaded and shaded with edges run in that order on the same Telos host. Setup times include scene installation and camera setup. Ready includes setup, one render and GPU queue completion, excluding conversion. It does not guarantee on-screen presentation.

Each conveyor pass runs an orbit for 20 seconds with a moving camera and one requestAnimationFrame per render. Interval percentiles reflect browser scheduling and refresh rate as well as rendering. The base view draws every body. The close view culls 861 of 1,000 or 9,861 of 10,000 bodies. Each pass checks 100 hits on eight known bolt heads or boxes plus an empty ray. Pick timing measures the Telos face picker alone, including the first call. All values are milliseconds except counts.

| Conveyor | Edges | Draws | Convert once | Setup | Ready | Frames | Interval p95 / max | Pick p95 / max |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | off | 8 | 3.5 | 3.3 | 44 | 2880 | 7.0 / 7.1 | 0.5 / 5.9 |
| 100 | on | 9 | | 5.8 | 38 | 2880 | 7.0 / 7.7 | 0.4 / 0.9 |
| 1,000 | off | 8 | 41 | 14.5 | 68 | 2880 | 7.0 / 7.3 | 0.6 / 18.5 |
| 1,000 | on | 9 | | 23.1 | 55 | 2880 | 7.0 / 9.0 | 0.6 / 1.0 |
| 10,000 | off | 8 | 283 | 66 | 120 | 2880 | 7.0 / 8.9 | 1.3 / 118.3 |
| 10,000 | on | 9 | | 190 | 278 | 2489 | 13.9 / 14.0 | 3.3 / 4.7 |

The shorter two-second box controls at 100, 1,000 and 10,000 bodies used one draw without edges and two with them. All six had a p95 interval of 7.0 ms. At 10,000 the adapter took 31 ms and the edge pass took 196 ms to queue completion. The conveyor's longest picker call (118 ms) merits separate investigation despite its good steady-state p95. No pick was missed in the six packets across the two passes. These rays exercise visible faces and empty space only.

## Production browser

The same editor build ran locally in a fresh Chrome context per sample at 1600 × 960 and DPR 1. Start in a ready local workspace, open a real Firmament file through the file input and wait for Ready, the expected visible mesh and field counts, then two animation frames. The timer excludes application boot. The fallback check uses the WebGL backend marker, camera and occurrence count in the status bar. It is a weaker check than Telos scene counts. Screenshots accompany each successful open. Only WebGPU runs the selection test. Click timing starts after pointer movement, includes browser automation and ends one animation frame after seeing one face target on the intended occurrence. This measures the UI highlight state, with no readback of the final pixel.

| Open | Telos ready ms | Meshes + fields | Edge records | Longest main-thread task, ms | WebGL ready ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| Boxes 100 | 919 | 100 + 0 | 1200 | <50 | |
| Boxes 1,000 | 2921 | 1000 + 0 | 12000 | 83 | |
| Rollers 100 | 2765 | 84 + 16 | 512 | <50 | 2840 |
| Rollers 1,000 | 13304 | 840 + 160 | 5120 | 118 | 13127 |

At **10,000 bodies both production editor runs timed out**. At 110 s each was still building revision 1 while displaying revision 0, a single field from the preceding model. Neither counted as a successful open. The profile of the 1,000-body job motivates follow-up tests but cannot identify the exact point of either timeout.

Each populated timing cell is one open. The 100-body Auto picks on the eight roller tubes took 61, 40, 46, 35, 40, 43, 42 and 42 ms. At 1,000 they took 208, 257, 190, 222, 182, 212, 260 and 251 ms. All eight hit the requested distinct roller faces at each size. The larger sample already misses the 100 ms interaction goal. This does not establish a production p95. On boxes Auto hit all three intended faces at 100. At 1,000 Auto returned edge 7 of the right box (B00) on the first center ray. That run failed the face check. With Faces explicitly selected, B00 through B04 succeeded, then B05 returned no selection. A 20 mm box is only a few pixels wide at that fit. These misses warrant a zoom and pixel-quantization test before changing picker priorities.

### Isolating the WASM worker

The SDK run requests triangle meshes from the production AOT worker and includes profiling. The editor uses the default mixed presentation. Times are milliseconds from one sequence per scene. Edits show setSource completion followed by total time through adaptation, scene replacement and a GPU fence. They exclude React and the model tree.

| Rollers | Worker boot | Compile | M0 | Overlap | Unchanged | Move | One bolt | Shared | Restore |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 718 | 3263 | 34 | 1111 | 187 / 200 | 1101 / 1114 | 1240 / 1256 | 184 / 197 | 204 / 217 |
| 1,000 | 729 | 13242 | 1592 | 9328 | 2156 / 2228 | 3257 / 3318 | 3352 / 3441 | 2229 / 2290 | 2240 / 2300 |

The SDK reported 412,464 transferred buffer bytes at both sizes, with 2.3 and 9.3 ms transport overhead. The worker counts transferable buffers only. Occurrence objects and other structured-clone data are additional. The SDK checks the move, bolt heights and count on each update. The separate native session checks every placement.

### Where Auto spends time

An isolated CPU profile over eight 1,000-body pointer moves and clicks attributed 1.18 s of 2.25 s sampled time to the Helios selection dispatcher in `src/viewport/Viewport.tsx`, including 0.99 s in the [Telos picker](../../../../Aetheris.Web.Runtime/telos/src/pick.ts#L122). The profile includes hover. A separate unprofiled Faces-only pass took 127, 114, 108, 115, 107, 114, 114 and 100 ms to highlight the same eight rollers. The median dropped from 217 to 114 ms. Auto checks edges first and falls back to faces. The edge path projects each eligible line segment into screen space. A direct face query skips ordinary line geometry. Test a spatial candidate filter and reuse projected segments while the camera and geometry are unchanged. Preserve visibility, selection priority, overlays and occlusion.

## Scope

This establishes a baseline on a single Windows workstation. The 10,000-body runs are capacity probes. The 110-second editor guard was chosen to bound each probe. No extrapolation to a completion time is justified for a timeout. A warm control replay is separate from a complete authored assembly open.

Native refers to the kernel runner. The Desktop shell, deployed Sites build, the 20-cycle retention soak, browser memory accounting, edge occlusion and isolation tests, solved moving joints and larger tiers remain unqualified. The browser timing runs were sequential. Supporting diagnostic and documentation work continued during the session. The compiler profile omits exact candidate counts and the UI profile measures sampled main-thread time. No performance gate should be inferred for shared CI runners.


## Next experiment

1. Index occurrence paths once per assembly expansion. Preserve uniqueness checks, stable path spelling, semantic owner references and both relative and absolute placements. Test unchanged and move separately, then check serial and parallel geometry, packet and refusal parity. The 3,000-body matrix comparison isolates broader authoring work. It cannot predict the exact speedup from one change.
2. Instrument the solid overlap phase before changing it. The [display-bounds cross-check](../../../../scripts/large-assembly/candidates.py) counted 72, 720 and 7,200 positive box intersections out of 4,950, 499,500 and 49,995,000 possible conveyor pairs. At each size there were just eight combinations of ordered definition, orientation and relative translation. For 10,000 boxes there were zero positive intersections. These are estimates derived independently from the display mesh. The kernel does not expose narrow-phase counts here.

   The current pair key includes both world transforms. Test reuse within a build first for pure common translations of identical definitions with the same tolerance and contact conditions. Reconstruct pair-specific witnesses in world space. Compare every verdict with the uncached path, including interference, tangency, allowed fits, a near miss, and one intentionally displaced copy. Avoid assuming that a bounds hit is a collision.
3. Profile the editor selection path separately. Keep the forced-mesh replay and mixed editor cases distinct. Retain edges, field display, highlighting and occurrence identity. Do not relax geometry validation to improve any timing.


## Reproduction

Run the following in Aetheris with Python 3.10+ and .NET 10. Generated sources, manifests, JSONL, stderr and optional native packets stay in `artifacts/local/large-assembly`. Repeating a named run replaces its local samples. The Python driver sets a 2 GiB managed heap ceiling per child process and a wall-clock limit. It stops on a timeout, bad exit or reported unchecked overlap.

```powershell
$d = 'artifacts/local/large-assembly'
$s = 'scripts/large-assembly'
python -B "$s/generate.py" 1 10 30 100
python -B "$s/generate.py" 30 --baked
dotnet build "$s/measure.cs" -c Release -o "$d/bin"
python -B "$s/native.py" boxes-100 line-100 --mode check
python -B "$s/native.py" boxes-100 line-100 --mode check --threads 1
$env:ASSEMBLY_PACKET = '1'
python -B "$s/native.py" boxes-100 line-100 boxes-1000 line-1000 --mode edits --processes 3 --sessions 3
python -B "$s/native.py" boxes-3000 line-3000 boxes-3000-baked line-3000-baked --mode repeat
python -B "$s/native.py" line-10000 boxes-10000 --mode base --timeout 125
python -B "$s/summary.py"
```

Count display-box candidates separately with `python -B scripts/large-assembly/candidates.py line-100 line-1000 line-10000 boxes-10000`. For an optional CPU trace, run `dotnet-trace collect --profile dotnet-sampled-thread-time --output "$d/bind.nettrace" -- dotnet "$d/bin/measure.dll" "$d/boxes-3000" repeat 1` outside the timing suite.

Run the browser lanes from the sibling HeliosCAD checkout with Chrome and its npm dependencies installed. JSONL goes to stdout. Native packets are required only by the packet lane. The editor records images under the same local artifact directory. Run each command individually so a refusal or timeout remains visible. The watchdog closes the test browser after 120 seconds plus orbit time. The editor scene check has a 110-second budget after the file opens in the workspace.

```powershell
npm run sdk:install:production
npm run build
$b = 'scripts/benchmark-large-assembly.mjs'
foreach ($n in 100,1000,10000) {
    node $b packet "line-$n" 20
    node $b packet "boxes-$n" 2
}
foreach ($n in 100,1000) {
    node $b editor "line-$n" 0 8
    node $b sdk "line-$n" 0 2
    node $b editor "boxes-$n" 0 3
    node $b webgl "line-$n"
}
node $b editor boxes-1000 0 8 --faces
node $b editor line-1000 0 8 --profile
node $b editor line-1000 0 8 --faces
node $b editor line-10000 0 8
node $b editor boxes-10000 0 3 --faces
```
