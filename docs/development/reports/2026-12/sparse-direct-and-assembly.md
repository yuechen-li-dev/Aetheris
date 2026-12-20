# Sparse library: direct Cholesky, array rows, FEA default

Follow-up to `sparse-solver.md`. That report left three gaps:

- no direct solver, while FEA's thin-wall and 3D systems took thousands of PCG iterations;
- assembly in a `SortedDictionary` per row;
- IC(0) in natural order, which breaks down on thin walls.

## Changes

- **`SparseCholesky`** (`Aetheris.Sparse`). Up-looking sparse LLᵀ with an elimination tree (path compression) and exact
  column counts (one row-subtree walk per row). Both are written from the textbook algorithms; CSparse is LGPL and is
  used only as an external control in the benchmark.
  - `Analyze` gives the ordering and the exact factor size before any numeric work.
  - `Refactor` reuses the analysis for new values with the same pattern.
  - The factor throws at the first nonpositive pivot and checks its symbolic counts exactly, so an analysis bug fails
    loudly instead of writing into another column.
- **Ordering.** Approximate minimum degree on the quotient graph (Amestoy, Davis and Duff): elements stand for their
  cliques, covered elements are absorbed, edges inside a new element are pruned, and degrees use the published
  approximate bound. Deterministic. The first version formed fill cliques explicitly in hash sets and was 8–16× slower
  to order; it was replaced.
- **`SparseRow`.** Sorted parallel arrays with binary search and in-place insertion replace the per-row
  `SortedDictionary`. Same operations (`Count`, `TryGetValue`, indexer, `Remove`, ordered enumeration), and the same
  accumulation order, so assembled values are bit-identical. A non-finite sum is now rejected before it is stored, as
  before.
- **FEA.**
  - A `SparseCholeskyPreconditioner` (an exact factor used as the PCG preconditioner) is the default in
    `LinearElasticSolver` and in the thin-wall solver's unbent path. The adapter keeps every piece of evidence it
    reported: the recomputed residual, the history, the iteration count and the convergence flag.
  - Fallback: if the symbolic factor exceeds 20M entries (about 240 MB) or a pivot is not positive, Jacobi
    (linear-elastic) or the IC(0) shift ladder (thin wall) runs as before.
  - Explicit `ExperimentalPreconditioner` choices are unchanged, and `SparseCholesky` is a new explicit choice.
  - `SolverConvergence.Method` names the preconditioner that ran.
  - The bounded RCM skyline factor for formed sheets is unchanged.

## Evidence

**Factorization against CSparse 4.4.1** (AMD Cholesky), 2D Dirichlet Poisson grids. Container timings, median of five
batches:

| Grid | Factor nonzeros (Aetheris / CSparse) | Aetheris ordering + factor | CSparse setup | Solve (Aetheris / CSparse) | IC(0) PCG, one solve |
|---|---|---|---|---|---|
| 64² | 72,678 / 67,200 | 6.9 + 2.5 ms | 4.2 ms | 0.17 / 0.24 ms | 6.4 ms |
| 128² | 381,777 / 381,322 | 32.8 + 20.6 ms | 24.5 ms | 0.90 / 1.42 ms | 48.0 ms |
| 256² | 2,039,288 / 1,971,395 | 175.7 + 219.2 ms | 168.8 ms | 4.60 / 7.52 ms | 385.0 ms |

Setup is about 2× CSparse's. Fill is within 0.1–8%. Solves are about 1.5× faster. One factorization costs about the
same as one IC(0) PCG solve on the 256² grid, and every later right-hand side then takes 4.6 ms instead of 385 ms.

**Assembly.** In-process timing of the builder during FEA assembly:

| Case | `Add` calls | Before (`SortedDictionary`) |
|---|---|---|
| solid 12×3×4 | 82,944 | 12.3 of 74.7 ms of assembly |
| X1 | 255,565 | 59.5 of 187.6 ms of assembly |

`SparseRow` cut non-solver time 10–35% across the layer probe. All 18 probe rows were identical in every reported
field (unknowns, iterations, residual, tip displacement, error against Euler–Bernoulli) before the solver default
changed.

**FEA layer probe with the direct default.** Container timings; slenderness 100 and 200:

| Case | Iterations | Tip | Total ms |
|---|---|---|---|
| solid 12×3×4 @200 | 5,765 → 2 | 0.231557 µm, unchanged | 308.3 → 94.4 |
| solid 12×3×2 @200 | 1,474 → 2 | unchanged | 112.5 → 77.4 |
| X1-depth0 @100 | 583 → 2 | 48.227066 → 48.227062 µm (−8e-8, the PCG tolerance) | 468.0 → 225.6 |
| **X1-depth0 @200** | **10,000, stagnated → 2** | **failed → 24.074820 µm** | **failed → 229.4** |

X1's error against Euler–Bernoulli is −3.17%, −3.55% and −3.70% at slenderness 50, 100 and 200: a smooth trend, not
an artifact. The layered-plate (`projected`) cases use their own solver; they only gained from `SparseRow`.

**Tests.**

- `SparseCholeskyTests`: grids and random SPD matrices in both orderings to a residual below 1e-13; minimum degree is
  a permutation and cuts fill; refactor reuse; indefinite and mismatched input refused.
- `SparseRowTests`: 4,000 random operations against `SortedDictionary`, and an overflowing sum refused without being
  stored.
- Two FEA tests changed:
  - `CannotQualifyAFailedSolve` forced failure with one iteration, which an exact factor meets. It now uses zero.
  - The M5 aggregation test uses Jacobi iteration counts as conditioning evidence, so it now asks for Jacobi
    explicitly.

Lane: `affected --include-slow`, 22 projects, 0 failed.

## Left

- **Setup speed.** About 2× CSparse: no supernodes, and a list-based quotient graph. Fine at FEA sizes. Worth doing
  for systems near a million unknowns.
- **The formed-sheet path** still uses the RCM skyline factor. It could move to `SparseCholesky`, which has a better
  ordering; its tests pin the skyline name.
- **Assembly is now mostly element integration** (the X1 quadrature at order 3), not the matrix.

## Verdict

Success. FEA's default solve is direct, robust to conditioning, and up to 3× faster per analysis. The one stagnating
probe case now solves. Assembly no longer pays a tree per row.
