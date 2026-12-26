using Aetheris.Kernel.Core.Math;
using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics;

/// <summary>Mutable FEA assembly. Solve uses a fresh CSR snapshot after boundary conditions.</summary>
public sealed class SparseSymmetricMatrix
{
    private readonly SparseBuilder builder;
    private IReadOnlyList<SparseRow> rows => builder.Rows;
    public CsrMatrix ToCsr() => builder.Freeze();

    public SparseSymmetricMatrix(int size)
    {
        if (size < 1) throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        builder = new(size, size);
    }

    public int Size { get; }
    public int Nonzeros => rows.Sum(row => row.Count);
    public IReadOnlyList<SparseRow> Rows => rows;
    public double this[int row, int column] => rows[row][column];

    public void Add(int row, int column, double value)
    {
        if (!double.IsFinite(value)) throw new ArithmeticException("Sparse assembly received a non-finite value.");
        if (double.Abs(value) < 1e-30) return;
        builder.Add(row, column, value);
    }

    /// <summary>Add to one row at ascending columns.</summary>
    public void AddRow(int row, ReadOnlySpan<int> columns, ReadOnlySpan<double> values)
    {
        if (!rows[row].AddSorted(columns, values, 1e-30)) throw new ArithmeticException("Sparse assembly received a non-finite value.");
    }

    public double[] Multiply(IReadOnlyList<double> vector)
    {
        var result = new double[Size];
        for (var row = 0; row < Size; row++)
            foreach (var item in rows[row]) result[row] += item.Value * vector[item.Key];
        return result;
    }

    public double MaximumAsymmetry()
    {
        var maximum = 0d; var gate = new object();
        Parallel.For(0, Size, () => 0d, (row, state, most) =>
        {
            var columns = rows[row].Columns; var values = rows[row].ValueSpan;
            // An entry above the diagonal is met from its own row; it needs a look from here only if the other side has none.
            for (var k = 0; k < columns.Length; k++)
                if (columns[k] < row || !rows[columns[k]].TryGetValue(row, out var other)) most = double.Max(most, double.Abs(values[k] - this[columns[k], row]));
            return most;
        }, most => { lock (gate) maximum = double.Max(maximum, most); });
        return maximum;
    }

    public bool IsFinite() => rows.All(row => row.Values.All(double.IsFinite));

    public (double MinimumDiagonal,double MaximumDiagonal,double DiagonalRatio,double MinimumRowNorm,double MaximumRowNorm,double RowNormRatio) ConditioningProxy()
    {
        var diagonals=Enumerable.Range(0,Size).Select(i=>double.Abs(this[i,i])).Where(value=>value>0).ToArray();
        var norms=rows.Select(row=>double.Sqrt(row.Values.Sum(value=>value*value))).Where(value=>value>0).ToArray();
        var minD=diagonals.Length==0?0:diagonals.Min();var maxD=diagonals.Length==0?0:diagonals.Max();var minR=norms.Length==0?0:norms.Min();var maxR=norms.Length==0?0:norms.Max();
        return(minD,maxD,minD==0?double.PositiveInfinity:maxD/minD,minR,maxR,minR==0?double.PositiveInfinity:maxR/minR);
    }

    public bool IsPositiveDefiniteByDenseCholesky(double relativePivotTolerance=1e-12)
    {
        var lower=new double[Size,Size];var scale=Enumerable.Range(0,Size).Max(i=>double.Abs(this[i,i]));
        for(var i=0;i<Size;i++)for(var j=0;j<=i;j++)
        {
            var sum=this[i,j];for(var k=0;k<j;k++)sum-=lower[i,k]*lower[j,k];
            if(i==j){if(!double.IsFinite(sum)||sum<=scale*relativePivotTolerance)return false;lower[i,j]=double.Sqrt(sum);}
            else lower[i,j]=sum/lower[j,j];
        }
        return true;
    }

    public SparseSymmetricMatrix Copy()
    {
        var copy = new SparseSymmetricMatrix(Size);
        for (var row = 0; row < Size; row++)
            copy.rows[row].CopyFrom(rows[row]);
        return copy;
    }

    /// <summary>Fix degrees of freedom. The matrix is symmetric, so a fixed one's row names every row that has it.</summary>
    public void ApplyDirichlet(IReadOnlyDictionary<int, double> prescribed, double[] load)
    {
        foreach (var pair in prescribed.OrderBy(item => item.Key))
        {
            var dof = pair.Key;
            var value = pair.Value;
            foreach (var row in rows[dof].Select(item => item.Key).ToArray())
            {
                if (row == dof) continue;
                if (rows[row].Remove(dof, out var coefficient)) load[row] -= coefficient * value;
            }
            rows[dof].Clear();
            rows[dof][dof] = 1;
            load[dof] = value;
        }
    }
}

public static class PreconditionedConjugateGradient
{
    public static (double[] Solution, SolverConvergence Convergence) Solve(SparseSymmetricMatrix matrix,
        double[] rhs, double relativeTolerance = 1e-9, int? maximumIterations = null)
    {
        var csr = matrix.ToCsr();
        return Run(csr, rhs, new Jacobi(csr).Apply, relativeTolerance, maximumIterations);
    }

    public static (double[] Solution, SolverConvergence Convergence) Solve(SparseSymmetricMatrix matrix,
        double[] rhs, ISpdPreconditioner preconditioner, double relativeTolerance = 1e-9, int? maximumIterations = null)
        => Run(matrix.ToCsr(), rhs, preconditioner.Apply, relativeTolerance, maximumIterations);

    internal static (double[], SolverConvergence) Run(CsrMatrix matrix, double[] rhs,
        LinearMap apply, double tolerance, int? limit)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var x = new double[matrix.RowCount];
        var history = new List<double>();
        var preconditioned = new List<double>();
        var result = new PcgSolver(x.Length).Solve(matrix.Multiply, rhs, x, apply, tolerance, limit, sample =>
        {
            history.Add(sample.Residual);
            preconditioned.Add(sample.PreconditionedResidual);
        }, restartOnDrift: false);
        bool reachedTarget = result.Status is PcgStatus.Converged or PcgStatus.RecursiveToleranceOnly;
        return (x, new SolverConvergence(reachedTarget, result.Iterations, result.InitialResidual,
            history.Count == 0 ? result.FinalResidual : history[^1], history,
            System.Diagnostics.Stopwatch.GetElapsedTime(started), preconditioned)
        {
            RecomputedResidual = result.Status is PcgStatus.Converged or PcgStatus.RecursiveToleranceOnly
                or PcgStatus.IterationLimit ? result.FinalResidual : null
        });
    }
}

public interface ISpdPreconditioner
{
    string Name { get; }
    double[] Apply(IReadOnlyList<double> residual);

    // Preserve existing custom FEA preconditioners. Built-ins override the span path.
    void Apply(ReadOnlySpan<double> residual, Span<double> result)
    {
        var applied = Apply(residual.ToArray());
        if (applied.Length != result.Length) throw new ArgumentException("Preconditioner size mismatch.");
        applied.CopyTo(result);
    }

    internal static double[] Evaluate(ISpdPreconditioner map, IReadOnlyList<double> residual)
    {
        var output = new double[residual.Count];
        map.Apply(residual as double[] ?? residual.ToArray(), output);
        return output;
    }
}

public sealed class IdentityPreconditioner(int size) : ISpdPreconditioner
{
    public string Name => "Identity";
    public double[] Apply(IReadOnlyList<double> residual) => ISpdPreconditioner.Evaluate(this, residual);

    public void Apply(ReadOnlySpan<double> residual, Span<double> result)
    {
        if (residual.Length != size || result.Length != size) throw new ArgumentException("Preconditioner size mismatch.");
        residual.CopyTo(result);
    }
}

public sealed class JacobiPreconditioner : ISpdPreconditioner
{
    private readonly Jacobi factor;
    public JacobiPreconditioner(SparseSymmetricMatrix matrix) : this(matrix.ToCsr()) { }
    internal JacobiPreconditioner(CsrMatrix matrix) => factor = new(matrix);
    public string Name => "Jacobi";
    public double[] Apply(IReadOnlyList<double> residual) => ISpdPreconditioner.Evaluate(this, residual);
    public void Apply(ReadOnlySpan<double> residual, Span<double> result) => factor.Apply(residual, result);
}

public sealed class BlockJacobi3Preconditioner:ISpdPreconditioner
{
    private readonly double[][] lower;
    public BlockJacobi3Preconditioner(SparseSymmetricMatrix matrix)
    {
        if(matrix.Size%3!=0)throw new InvalidOperationException("3x3 block Jacobi requires three displacement components per geometric basis mode.");lower=new double[matrix.Size/3][];
        for(var block=0;block<lower.Length;block++)
        {
            var i=3*block;var l00=Root(matrix[i,i],block);var l10=matrix[i+1,i]/l00;var l20=matrix[i+2,i]/l00;var l11=Root(matrix[i+1,i+1]-l10*l10,block);var l21=(matrix[i+2,i+1]-l20*l10)/l11;var l22=Root(matrix[i+2,i+2]-l20*l20-l21*l21,block);lower[block]=[l00,l10,l20,l11,l21,l22];
        }
    }
    public string Name=>"BlockJacobi3";
    public double[] Apply(IReadOnlyList<double> residual) => ISpdPreconditioner.Evaluate(this, residual);
    public void Apply(ReadOnlySpan<double> residual, Span<double> result)
    {
        if (residual.Length != 3 * lower.Length || result.Length != residual.Length)
            throw new ArgumentException("Preconditioner size mismatch.");
        for(var block=0;block<lower.Length;block++)
        {
            var i=3*block;var l=lower[block];var y0=residual[i]/l[0];var y1=(residual[i+1]-l[1]*y0)/l[3];var y2=(residual[i+2]-l[2]*y0-l[4]*y1)/l[5];result[i+2]=y2/l[5];result[i+1]=(y1-l[4]*result[i+2])/l[3];result[i]=(y0-l[1]*result[i+1]-l[2]*result[i+2])/l[0];
        }
    }
    private static double Root(double value,int block){if(!double.IsFinite(value)||value<=0)throw new InvalidOperationException($"3x3 block Jacobi encountered a nonpositive pivot in block {block}: {value:R}.");return double.Sqrt(value);}
}

/// <summary>
/// An exact sparse Cholesky factor used as the PCG preconditioner, so the solve is direct and PCG verifies the residual.
/// Built only when the symbolic factor fits the entry limit and every pivot is positive; otherwise the caller keeps its
/// iterative preconditioner.
/// </summary>
public sealed class SparseCholeskyPreconditioner : ISpdPreconditioner
{
    /// <summary>About 960 MB of factor, or 240 MB in a browser. Beyond it a solve takes thousands of iterations, so minutes.</summary>
    public static readonly int DefaultFactorEntryLimit = OperatingSystem.IsBrowser() ? 30_000_000 : 120_000_000;
    private readonly SparseCholesky factor;

    private SparseCholeskyPreconditioner(SparseCholesky factor) => this.factor = factor;

    public string Name { get; private init; } = "Sparse Cholesky (minimum degree)";
    public long FactorNonzeros => factor.FactorNonzeros;

    /// <param name="elements">The nodes of three displacements that each cell couples, and where it is, to order by geometry; null orders by the matrix alone.</param>
    public static SparseCholeskyPreconditioner? TryCreate(CsrMatrix matrix, out string? refusal, int? factorEntryLimit = null, IReadOnlyList<(int[] Nodes, Point3D At)>? elements = null)
    {
        var analysis = elements is not null ? SparseCholesky.Analyze(matrix, 3, elements.Select(e => e.Nodes).ToArray(), elements.Select(e => (e.At.X, e.At.Y, e.At.Z)).ToArray())
            : SparseCholesky.Analyze(matrix);
        int limit = factorEntryLimit ?? DefaultFactorEntryLimit;
        if (analysis.FactorNonzeros > limit)
        {
            refusal = $"The Cholesky factor would hold {analysis.FactorNonzeros} entries, above the limit of {limit}.";
            return null;
        }
        try { analysis.Refactor(matrix); }
        catch (InvalidOperationException exception)
        {
            refusal = exception.Message;
            return null;
        }
        refusal = null;
        return new(analysis) { Name = elements is null ? "Sparse Cholesky (minimum degree)" : "Sparse Cholesky (nested dissection)" };
    }

    public double[] Apply(IReadOnlyList<double> residual) => ISpdPreconditioner.Evaluate(this, residual);
    public void Apply(ReadOnlySpan<double> residual, Span<double> result) => factor.Solve(residual, result);
}

public sealed class IncompleteCholeskyZeroPreconditioner : ISpdPreconditioner
{
    private readonly IncompleteCholeskyZero factor;
    public IncompleteCholeskyZeroPreconditioner(SparseSymmetricMatrix matrix, double diagonalShift = 0)
        : this(matrix.ToCsr(), diagonalShift) { }

    internal IncompleteCholeskyZeroPreconditioner(CsrMatrix matrix, double diagonalShift)
    {
        DiagonalShift = diagonalShift;
        factor = new(matrix, diagonalShift);
    }

    public string Name => "IC(0)";
    public double DiagonalShift { get; }
    public double[] Apply(IReadOnlyList<double> residual) => ISpdPreconditioner.Evaluate(this, residual);
    public void Apply(ReadOnlySpan<double> residual, Span<double> result) => factor.Apply(residual, result);
}

public sealed record SymmetricDiagonalScaling(SparseSymmetricMatrix Matrix,double[] RightHandSide,double[] Scale,double MinimumScale,double MaximumScale)
{
    public static SymmetricDiagonalScaling Create(SparseSymmetricMatrix source,IReadOnlyList<double> rhs)
    {
        var scale=new double[source.Size];
        for(var i=0;i<source.Size;i++){var diagonal=source[i,i];if(!double.IsFinite(diagonal)||diagonal<=0)throw new InvalidOperationException($"Symmetric equilibration requires a finite positive diagonal at row {i}; got {diagonal:R}.");scale[i]=1/double.Sqrt(diagonal);}
        var matrix=new SparseSymmetricMatrix(source.Size);
        for(var row=0;row<source.Size;row++)foreach(var item in source.Rows[row])matrix.Add(row,item.Key,item.Value*scale[row]*scale[item.Key]);
        var load=new double[source.Size];for(var i=0;i<load.Length;i++)load[i]=rhs[i]*scale[i];
        return new(matrix,load,scale,scale.Min(),scale.Max());
    }
    public double[] Recover(IReadOnlyList<double> scaledSolution){var result=new double[Scale.Length];for(var i=0;i<result.Length;i++)result[i]=Scale[i]*scaledSolution[i];return result;}
}
