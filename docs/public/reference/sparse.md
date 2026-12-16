# Sparse linear algebra in C#

Reference `Aetheris.Sparse/Aetheris.Sparse.csproj` from a .NET 10 project.
The library uses managed double precision and has no runtime package dependencies.

## Solve an assembled system

For a symmetric positive definite system, assemble both triangles and impose
any constraints before freezing. The following system has three unknowns.

```csharp
using Aetheris.Sparse;

var assembly = new SparseBuilder(3, 3);
for (int i = 0; i < 3; i++) assembly.Add(i, i, 2);
for (int i = 0; i < 2; i++)
{
    assembly.Add(i, i + 1, -1);
    assembly.Add(i + 1, i, -1);
}
var a = assembly.Freeze();
var solver = new PcgSolver(a.RowCount);
LinearMap multiply = a.Multiply;
LinearMap apply = new IncompleteCholeskyZero(a).Apply;
var x = new double[3];
var report = solver.Solve(multiply, [0, 0, 4], x, apply, relativeTolerance: 1e-10);
if (!report.Converged) throw new InvalidOperationException(report.Status.ToString());
Console.WriteLine(string.Join(", ", x)); // approximately 1, 2, 3
```

- `SparseBuilder.Add` sums repeated entries in insertion order. Cancellation
  retains an explicit zero, which matters for incomplete factorization.
  `Freeze` copies the sorted rows. Reuse the snapshot until the matrix changes.
- For an existing CSR producer, `CsrMatrix.FromArrays(columnCount, rowOffsets,
  columnIndices, values)` copies and validates zero-based data. Each row must
  have strictly increasing column indices. The offsets start at zero and
  end at the number of stored values. Empty rows are legal.
- Reuse the matrix, factor, delegates and solver across right-hand sides.
  Each solve clears the solution and starts from zero. Each simultaneous solve
  needs its own solver and output. Input and output storage must be disjoint.
- A matrix-free `LinearMap` can replace either delegate. It must overwrite every
  output element. For unpreconditioned CG omit `apply`. For diagonal scaling
  use `new Jacobi(a).Apply`. IC(0) reads the lower triangle in natural order
  and refuses nonpositive pivots. A caller-selected nonnegative diagonal shift
  changes the factor alone. Rebuild the factor when the matrix changes.

## Understand the stopping rule

PCG assumes a fixed SPD operator and SPD preconditioner. Breakdown checks cannot
certify those properties. Before reporting convergence, the solver recomputes
`||b - A x||₂ / ||b||₂`. A zero load returns zero immediately. If the estimate
was optimistic, the solver restarts with the measured residual within the same
iteration budget. `MatrixProducts` includes verification products. An optional
observer records a sample at iteration zero and after updates. Recording the
terminal preconditioned norm incurs one extra application.

For comparison with older studies, `restartOnDrift: false` returns
`RecursiveToleranceOnly` when only the estimate meets the target. This result
has `Converged == false`. The existing FEA adapter preserves the historical
meaning of its own `SolverConvergence.Converged` and `FinalResidual`. Inspect
`RecomputedResidual` for the measured norm in solver coordinates. If scaling
was applied, check physical equilibrium separately.

## Apply one matrix to several loads

For `p` load cases, pack each input as `loads[dof * p + caseIndex]`.
Allocate `a.RowCount * p` output values in the same layout. Call
`a.MultiplyMany(loads, p, output)` for serial SIMD with a scalar tail or
`a.MultiplyManyParallel(loads, p, output, workers: 4)` for explicit row
partitioning. The parallel version takes arrays, uses the thread pool and
allocates scheduling state. Both overwrite all outputs, including empty rows.
These methods compute products. To solve each case, reuse the PCG workspace
with individual vectors and check each result.
