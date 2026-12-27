# Bench cold start: the floor after the first pass

Follow-up to `bench-cold-start-profile.md`, measured at Aetheris `62b9df5f` (the brep-bench pin). Tools: callgrind
(instruction counts) on 30 sampled passing cases, and wall time on a Ryzen 7 7700X (4-core Linux VM), with variants
interleaved over 40 sampled cases and 9 rounds.

## Where a median cold case goes

Median 48.6M instructions; shares are per-case means.

| Part | Median | Share | Note |
|---|---|---|---|
| Static bases at start-up | 16.8M | 36% | 14,941 types with GC statics, each a pinned allocation on the GC's slow path (about 1,100 instructions). About 13,000 are CoreLib generics over our types: `SZGenericArrayEnumerator<T>` 2,671, `EqualityComparer<T>` 2,569, `Array.Empty<T>` 2,043, `List<T>` 1,043 and more. ILC has no option to change this, and GC settings do not change it (checked: gen0 size, region size, hard limit, conserve memory, concurrent GC). |
| Compile and export | 26.6M | 54% | Diffuse first-touch. The STEP writer is about 10% (number formatting 4%). LINQ `ToArray` pipelines are 12% inclusive. Static constructors are 7.5%. Regex construction is about 5%. The Firmament parse itself is negligible. |

The mean is dominated by a tail. In `boolean/ring-of-balls`, half of 295M instructions is the sampled pcurve residual
(1,025 points per coedge), for sphere traces the analytic lift bound does not cover.

Wall time on the 7700X: `/bin/true` 0.58 ms, hello-world NativeAOT 1.62 ms, the runner's start-up 3.2 ms, median
case 12.4 ms, mean 56.5 ms. A box case takes 1,397 minor page faults and 33 MB resident, against 150 for hello-world.

## Tried, measured, not kept

| Change | Instructions (median case) | Wall time (7700X) |
|---|---|---|
| `[GeneratedRegex]` for 297 literal-pattern `Regex.Match(input, pattern)` sites | Regex −1.6M, static bases +1.4M: a wash, since each generated regex adds types whose statics are set up at every start | not kept |
| Plain string literals quoted and unquoted without System.Text.Json; lazy SHA-256 import receipt; non-crypto revolve plan signature | −0.2M | within noise (12.36 vs 12.43 ms) |
| `OptimizationPreference=Size`, `IlcFoldIdenticalMethodBodies`, both | binary −2% to −3.5% | within noise |

The kept-aside kernel changes are in a git stash ("perf-wip"). STEP output was byte-identical in every variant.

## What would move it

- **Start-up (about 1.6 ms over .NET's own floor):** fewer generic instantiations over distinct types, which is a
  codebase-wide refactor, or a runtime change that allocates GC static bases in bulk. The second is a reasonable
  dotnet/runtime proposal: any large NativeAOT app pays this.
- **The tail:** analytic lift bounds for more trace and surface pairs (traces on spheres and tori that are not
  parameter lines), so pcurve qualification stops sampling 1,025 to 8,193 points per coedge. This is geometry work
  that also speeds up interactive builds.
- **The median case:** no single hotspot left. Any gain comes from doing less work per build.

## Verdict

Honest stop for cheap cold-start fixes: the remaining floor is NativeAOT's eager static bases plus diffuse
first-touch, and the switches and micro-changes tried here do not move wall time. The next real gains are the
pcurve-bound work for the tail and, at start-up, a runtime-level change.
