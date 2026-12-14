# CIR surface intersection discovery (M3)

The old contour oracle returned zero segments on a small closed loop, a tangent point and a clear gap. The interval search distinguishes the gap from the other two. Refinement recovers the small loop. Tangency stays unresolved.

## Scope

`RestrictedFieldDiscovery.Discover` restricts the opposite operand's existing SDF tape to a rectangular plane or a finite cylindrical wall. Each dyadic UV cell gets a world box. For cylinders the box includes interior extrema of each world coordinate as well as the two axial limits. Discard a cell only if the interval lies wholly above or below the tolerance band. Keep the rest at the requested depth even when no corner crosses zero. An invalid interval, unsupported surface or exhausted query budget defers the entire patch.

`MaterializationReadinessAnalyzer` reports candidate counts per source from the whole opposite operand at depth 10 with the kernel tolerance and a 65,536-query budget per patch. The selected planar trim path uses the same adaptive search at depth 6 to preserve the existing snap spacing. Both keep the same analytic admission checks. Dense grids remain a test control.

## Evidence

Run from Aetheris with the Release build. The focused tests print the control counts.

```powershell
dotnet test Aetheris.Kernel.Firmament.Tests -c Release --filter FullyQualifiedName~RestrictedFieldDiscoveryTests --logger "console;verbosity=detailed"
```

The plane is the top of a 20 × 20 × 10 mm box. A unit sphere is offset by 0.0390625 mm on each in-plane axis. A 1e-7 mm band matches the earlier probe. Work counts include interval queries separately from point evaluations.

| Case | Depth | Queries | Retained cells | Result |
| --- | ---: | ---: | ---: | --- |
| 0.02 mm radius | 8 | 33 | 1 | Unresolved, all four corners outside |
| 0.02 mm radius | 12 | 181 | 36 | 68 point samples, one closed loop |
| Point tangency | 12 | 85 | 4 | No crossing segment |
| 0.0002 mm gap | 12 | 1 | 0 | Excluded at root |
| 0.5 mm radius | 8 | 229 | 48 | 96 samples, same 48 segments as 257² |
| 0.5 mm radius | 12 | 3,285 | 820 | 1,640 samples, one closed loop |

Dense 65² and 257² controls both miss the tiny loop. The large control shows why the depth matters. The deepest pass costs more evaluations than the 65² grid while resolving 820 segments instead of 12. Interval and point evaluation have different costs.

| Tool radius, mm | Queries at depth 8 | Cells out of 65,536 | Missed samples |
| --- | ---: | ---: | ---: |
| 3 | 2,069 | 520 | 0 |
| 4.99999 | 3,861 | 1,016 | 0 |
| 5 | 4,053 | 1,024 | 0 |
| 5.00001 | 4,053 | 1,024 | 0 |

For each perpendicular drill on a 5 mm radius wall, 16,384 independent analytic points are checked at depth 8 on the host and depth 10 on both operands. The tests include the periodic seam and probe near the equal-radius singularity. The previous fixed grid also found the regular cross-drill. The gain here is pruning.

A second planar test unions the small sphere with a larger offset sphere. At depth 12, two crossings about 1e-7 apart in normalized UV are about 2e-6 mm apart in space. Checking both distances before stitching recovers two closed loops instead of a spurious branch. The corner-hit check also prevents a single tangent vertex from producing a zero-length segment.

An additional local probe applied 20 shared rotations and translations to the 3 mm cross-drill. Nested placement follows the kernel's row-vector order. No misses among 163,840 samples, with at most 4,069 interval queries per host patch at depth 8. The focused suite keeps a tilted, nested placement test against independently transformed points.

## Local timings and qualification

Release .NET 10 on Windows, tiered compilation disabled. Median of nine trials after four warmups, from the already lowered field through marching squares, excluding stitching. The dense implementation allocates diagnostics per sample and grid data for all cells, so these figures compare the actual implementations, not the intrinsic costs of an interval and a point evaluation.

| Case | Dense 65² | Dense 257² | Adaptive depth 8 | Adaptive depth 10 | Adaptive depth 12 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Tiny loop | 2.168 ms | 81.281 ms | 0.021 ms | 0.040 ms | 0.137 ms |
| Larger control | 2.165 ms | 77.423 ms | 0.169 ms | 0.668 ms | 2.660 ms |

Only the last two columns produce segments for the tiny loop. Depth 8 matches every segment of the larger dense 257² control. The timing harness and raw logs live under ignored `artifacts/local/cir-ssi/`. Tests check geometry and work counts rather than elapsed time.

The initial `affected --include-slow` lane passed 7,471 tests with two skips in 21 projects. After the nested-transform and stitching fixes, the M3-only comparison against `f5aaa896` passed 2,627 tests in 13 projects using `affected --base HEAD --include-slow` before commit. These runs overlap. All 13 focused cases passed. The CLI validated the Helios basic bracket.

## What remains

These are numerical candidate boxes. Sampling cannot prove branch completeness. The relative padding of the world box does not certify floating-point enclosure through every tape operation. The search covers source patches before trim clipping. It does not classify singularities, connect periodic seams, trace qualified curves, or emit pcurves or STEP topology. Coincident surfaces can exhaust the budget. M4 should start with regular branches and preserve unresolved cases for explicit review.
