# Concurrent compilation over mutually exclusive regions

Date: 2026-12-04

Firmament is not history-based. Two operations that cannot see each other's edits may run in either order, or at the same time, and leave the same solid. This report records the first scheduling work built on that property and what it bought.

## The model

- **Proof and commit.** An operation's proof reads the solid and nothing else: its entry, its clearance, the faces it will rewrite. Its commit edits the solid. Proofs of operations shown to keep apart run concurrently; commits happen once, in operation order. The output is therefore byte-identical at any thread count.
- **`KernelParallel.Map`** runs pure work items concurrently and returns their results in input order. If items fail, the first failure in input order is the one raised.
  - The first item runs on the calling thread and is timed. The pool joins only when the rest is worth more than about 2 ms, so a small build never starts it.
  - `AETHERIS_THREADS` caps the degree.
- **The per-compilation memo** (once-per-compilation Template and polygon expansion) flows with the execution context, not the thread, so work handed to the pool keeps it.
- **`AnalyticPatchBatch`.** A local edit is an `AnalyticPatchStep`: an envelope, a proof, and an emission into a shared `AnalyticPatchBuilder`.
  - Steps that pairwise keep apart are proved concurrently against the solid as it stands, emitted in order into one patch, and the shell is built and validated once. Faces opened by several steps receive all their loops in one rewrite.
  - Steps that do not keep apart, or a batch that does not close, are applied one at a time. The result is exactly what applying them in order gives, refusals included.

## Regions now scheduled this way

| Region | Mutex because | Commit |
| --- | --- | --- |
| Section-stack level bands, their transitions, the shared cavity hosts | Disjoint z-bands; pure functions of each band's operations | In level order |
| Pcurve recovery | Each coedge's trace depends on its own face and edge | Bindings added in face order |
| Uniform rounding clearance and planar checks | Each ball sample and each planar face is checked alone | First refusal in order |
| Planar blind drills | Axis segments, mouth to point, swollen by the widest radius, keep apart | One splice |
| Clipped cap additions without a root round, batched with the drills | Footprint-to-cap boxes keep apart from each other and from the drills | One splice |
| Uniform rounding corner plans | Each vertex's plan reads only its own edges, faces and the unchanged solid | Plans taken in vertex order; first refusal in order |

The corner planner also indexes edges by vertex once, instead of scanning every edge for every vertex.

Two pruning changes came with this work: the rounding clearance check skips faces whose boundary box lies beyond the ball, and the planar crossing test sweeps segments in x instead of comparing every pair.

## Evidence

- CTC-01, -03, -04, -05 and the 40-turn helical pipe build byte-identical STEP on 1 and 2 threads, against the pre-concurrency baseline.
- `ConcurrentCompilationDeterminismTests` builds CTC-01, -04 and -05 on 1, 2 and 4 threads with the threshold removed, and checks ordered results and first-failure-in-order.
- `AnalyticPatchBatchTests` checks that six drills spliced at once give the STEP of cutting them one at a time, on 1 and 4 threads, and that overlapping drills give the same refusal either way.

On a 2-core container, a thread-time trace of CTC-04 puts the concurrently scheduled phases at about a sixth of its compile. The pruning made it about 10% faster on one thread. A second thread did not measurably help. Earlier work this week had already made the proofs cheap, so this is expected.

## Where CTC-04's time is now

CTC-04's compile is one chain of commits. Each takes the solid the last one built:

1. Compose emission.
2. Uniform rounding, which rebuilds the whole solid with `TopologyBuilder` and is the largest single block.
3. The pocket mouth chamfer, the cap additions with their mitred root rounds, and the open bull-nose grooves and cross-drills. These splice through `BrepImportedEdgeFinish.Patch`, which retires geometry as well as adding it.
4. STEP export.

Concurrency pays here only once these commits become batchable patches.

## Rounding's build is not worth splitting

The plan was to split `LocalRounding.Build` into a concurrent geometry phase (contact points, end sections, cut curves, strip surfaces) and an ordered topology stitch. A thread-time trace of CTC-04 and CTC-05 after the corner-plan change says not to:

- `Build` is about 6% of compile. About half of that is the clearance and planar checks, which already run concurrently.
- The geometry such a split would move (`Trimmed`, `Cross`, the support feet, curve and surface construction) does not register: each is under 0.1% of compile.
- What remains is loop chaining (about 1%), binding validation and topology insertion. All of these are inherently ordered.

Splitting would add a phase boundary and gain nothing measurable, so it was not done. Rounding's remaining cost is the rebuild itself, which goes away only when rounding becomes a patch.

## Not done

- **Uniform rounding as a patch.** Rounding should emit only the region it rounds into a patch over the unchanged solid, instead of rebuilding the solid. That is the precondition for batching it with anything else.
- **Retiring patches.** `BrepImportedEdgeFinish.Patch` routes (mouth chamfers, mitred feet, rim finishes) need a batch form that merges retired-vertex and retired-edge sets and refuses overlap.
- **Explicit footprints.** Read and write sets should come from the AIR region contracts (`AffectedScope`, `EscapesOnlyThroughYield`) rather than per-step envelopes, so the compiler can prove mutex sets across routes and Compose operations.
- **Task-graph scheduling.** Independent bodies and assembly parts, where the parts share nothing and the gain is largest.
- **Measurement.** Every figure above comes from a 2-core container. The bench's 4-core figures have to come from the bench.

Verdict: meaningful progression. The ordered scheduler, the batch protocol and the determinism checks are in place, and every region moved onto them leaves the output unchanged. The speedup waits on turning the commit chain into batchable patches, uniform rounding first.
