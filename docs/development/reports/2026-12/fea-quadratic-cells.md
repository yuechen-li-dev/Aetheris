# Faster solid solves and quadratic cells

Solid stress read low against hand calculation, and the solver was also slower than it looked. This covers the first two steps of closing that gap.

## Why it was slow

Timing every phase of an 80 x 40 x 4 plate (49,260 unknowns) gave about 52 s, of which 25 s was fixing the constrained degrees of freedom and 17 s the factorization. Neither was in the reported timings.

- Fixing a degree of freedom scanned every row. The matrix is symmetric, so its own row names the others: 25 s became 0.05 s.
- The Cholesky factor is now multifrontal, with supernodes and one dense vectorised kernel, and is ordered by planes through the node positions. 17.5 s became 1.7 s. Planes need a third of the arithmetic of minimum degree here.
- Full cells of one size share a matrix, the others are built in parallel, and a cell's aggregated nodes are combined before they are inserted.

The solve takes about 8 s, with the same displacement and stress. `MechanicsPerformance.Factorization` reports the factor.

## Why it read low

An independent model (fitted twenty-seven-node hexahedra) puts the peak of `hole-plate-tension` at 31.4 MPa. Linear cells gave 28.1 MPa with 49,260 unknowns. Twelve other ways of smoothing the same solution did not fix this on coarse lattices: the cell does not carry the gradient.

`SolidCellOrder.Quadratic` adds twenty-node cells to the same lattice, cut-cell integration, aggregation, hanging nodes and boundary conditions. A cut cell uses a 125-point rule fitted to its occupied part. The reported stress is the mean of the cells around each node, carried by the shape functions. Reading the cells without the mean gave peaks of 40 to 45 MPa beside slivers.

| Run | Unknowns | Peak |
| --- | --- | --- |
| Linear, adaptive, from 60 x 30 x 3 | 24,627 | 30.6 MPa |
| Quadratic, adaptive, from 20 x 10 x 1 | 7,953 | 31.7 MPa |
| Quadratic, adaptive, from 20 x 10 x 2 | 12,159 | 31.4 MPa |
| Quadratic, adaptive, from 24 x 12 x 1 | 9,228 | 31.3 MPa |

The last takes 1.6 s in a warm process and 4 to 5 s from a cold command line, most of it just-in-time compilation. ShapeKit's command takes 1.9 s for the same plate, cold, and reports 32.0 MPa.

On the clamped cantilever, the linear adaptive study called 8.3 MPa converged. The quadratic one keeps finding a higher peak at the clamped edge and reports a singularity, which is what a fully clamped edge has.

## Limits

- Linear is still the default, and the lattice is still whatever the author typed.
- One geometry has been checked against an independent peak. Curved bars, torsion and pressure vessels have not.
- A body must still be a box, a prism with openings or an imported part. A plain cylinder is refused.
- The two-body contact spike still uses linear cells.
