# What to take from FieldCraft for the FEA solver

26 December 2026. Research only: no solver code changed.

FieldCraft (`tangency-labs/fieldcraft`, history up to 15 December 2026, MIT or Apache-2.0) was read: manual pages, module
comments, commit messages and parts of the code. It was not built or run, so every FieldCraft figure below is its own claim.
The Aetheris figures were measured here, on two cores.

Its `fcm` crate is the same method as ours: cells cut by the surface, no volume mesh, Nitsche supports, sparse Cholesky.

## A wrong answer in our solver: narrow slits are welded shut

One cell carries one set of shape functions. Where a cell, or two cells sharing a face, holds both sides of a gap, the
functions join the sides. FieldCraft's module comment on this (`islands.rs`) prompted the test.

A 60 x 20 x 10 mm steel bar is slit for 50 mm from one end at mid-height. Its back is fixed and 100 N pulls one prong up.

| Slit | Run | Largest displacement |
| --- | --- | --- |
| 1 mm | default study, reported **converged**, 5 % estimated error | 0.0061 mm |
| 1 mm | uniform 24 x 8 x 4 | 0.0061 mm |
| 1 mm | uniform 24 x 20 x 4 (a cell face runs along the slit) | 0.0065 mm |
| 1 mm | uniform 24 x 21 x 4 (a row of cells lies in the slit) | 0.0394 mm |
| 1 mm | uniform 36 x 21 x 4 (the same) | 0.0395 mm |
| 0.2 mm | default study, reported **converged** | 0.0060 mm |
| 4 mm | default study, reported unresolved | 0.0637 mm |
| 4 mm | uniform 24 x 15 x 4 | 0.0635 mm |

A prong with a rigid root deflects 0.030 mm by beam theory at 1 mm, so 0.039 mm with a flexible root is plausible and 0.006 mm
is not. The default study is 6.5 times too stiff and says it converged: the energy and peak stress it watches settle on the
welded part. Clamps, split hubs, forks, heat sinks and open sheet metal corners are exposed. The 4 mm slit is right only
because refinement happened to reach it.

**Fix:** sort each cut cell's material into connected pieces, give each piece its own shape functions, and share the functions
of a face only where material continues through it (Hansbo and Hansbo 2004). Then refine where a gap ends. FieldCraft
works from triangles. Ours should come from the exact region.

## Speed

One level of the study, seconds (factor time is for the current ordering, measured apart from the experiment):

| Part of the solve | Hinge, 46,008 unknowns |
| --- | --- |
| Factor | 9.1 |
| Supports, contacts, rank check | 5.7 |
| Recovery | 4.0 |
| Carry, residual, condition | 3.2 |
| Volume matrices | 1.1 |
| Quadrature, basis, classification, PCG | 0.9 |

1. **Order by cells instead of nodes** (George 1973; their `element_dissection`). A 38-line trial version was measured on our matrices:

   | Matrix | Fill | Operations | Factor time |
   | --- | --- | --- | --- |
   | Hinge, 33,384 | 39.7M to 33.6M | 128G to 90G | 4.9 s to 3.5 s |
   | Hinge, 46,008 | 64.5M to 52.8M | 268G to 184G | 9.1 s to 6.1 s |
   | Press, 49,866 | 64.4M to 57.9M | 214G to 207G | 10.1 s to 8.4 s |

   Minimum degree was worse than both on the larger hinge matrices.
2. **Factor independent subtrees in parallel.** Ours walks supernodes one at a time and threads only the dense kernel. Not
   measured here. Two cores will show little.
3. **Supports, contacts and recovery** together cost as much as the factor. Nothing in FieldCraft addresses this directly except
   the moment approach below, so it needs our own profile.
4. **A real iterative path.** Past the fill limit ours falls back to Jacobi, which took 6,645 iterations on the hinge. Theirs
   removes each cell's own unknowns exactly, then runs conjugate gradients with a two-level Schwarz preconditioner, stops on
   an energy estimate and gives way to the factor when it has cost as much. It is what allows larger models on 8 GB.
5. **Cell matrices from moments.** Integrate the cut cell by the divergence theorem, then build the matrix one axis at a time.
   Volume matrices and quadrature are a small share of our larger levels, so this waits unless we raise the degree.

## Accuracy and features

- **Degree 3 cells.** Their measurement for 2 % stress at a cavity: 16 cells a radius at degree 2, 4 at degree 3. Their basis is
  the full tensor product and ours is the 20-node cell, so the figures do not transfer directly.
- **Refine for curvature before the first solve,** from the turning of the surface across a cell. It may save a study cycle.
- **Nitsche factor computed per cell** from an eigenvalue problem. Ours is a fixed 100.
- **Say what the solver fell back on.** Every fallback has a count and a sentence in their result.
- **Frequency and buckling** reuse the same factorization. Gravity on bodies is small.

## Not taken

- Correcting the stress at a supported face with the Nitsche term. They measured it: better on coarse grids, but 1 to 2.5 %
  remains at the edge of the support and does not fall with refinement.
- Integrating over triangles. We have the exact surfaces.
- Their nonlinear mortar contact, for now. We agreed on linear.

In their finite cell solver, joints are only `bonded` and `sliding`. It has no pins, holds or poses from a motion.

## Proposed order

1. Separate pieces in a cell, with the fork as the test. A wrong answer that says converged comes before speed.
2. Order by cells.
3. Profile and cut supports, contacts and recovery.
4. Parallel subtrees.
5. The iterative path.
