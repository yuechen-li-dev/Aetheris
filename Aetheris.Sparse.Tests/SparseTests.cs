namespace Aetheris.Sparse.Tests;

public class SparseTests
{
    [Fact]
    public void FreezeSortsAccumulatesAndRetainsStructuralZeros()
    {
        var entries = new SparseBuilder(3, 4);
        entries.Add(0, 2, 7);
        entries.Add(0, 0, -2);
        entries.Add(0, 2, -7);
        entries.Add(2, 3, 1);
        entries.Add(2, 3, 3);
        var a = entries.Freeze();
        entries.Add(0, 0, 5);
        Assert.Equal(new[] { 0, 2, 2, 3 }, a.RowOffsets.ToArray());
        Assert.Equal(new[] { 0, 2, 3 }, a.ColumnIndices.ToArray());
        Assert.Equal(-2, a[0, 0]);
        Assert.Equal(3, entries.Freeze()[0, 0]);
        var y = new double[] { 2, 2, 2 };
        a.Multiply([1, 2, 3, 4], y);
        Assert.Equal(new double[] { -2, 0, 16 }, y);
        Assert.Throws<ArithmeticException>(() => entries.Add(0, 0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => entries.Add(0, 4, 0));
    }

    [Fact]
    public void CsrCopiesAndRejectsInvalidStructuresAndOverlap()
    {
        double[] values = [1, 2];
        var a = CsrMatrix.FromArrays(2, [0, 2, 2], [0, 1], values);
        values[0] = 9;
        Assert.Equal(1, a[0, 0]);
        Assert.Throws<ArgumentException>(() => CsrMatrix.FromArrays(2, [0, 2], [1, 1], values));
        Assert.Throws<ArgumentException>(() => CsrMatrix.FromArrays(2, [0, 2], [1, 0], values));
        Assert.Throws<ArgumentException>(() => CsrMatrix.FromArrays(2, [0, 3, 2], [0, 1], values));
        Assert.Throws<ArgumentException>(() => CsrMatrix.FromArrays(2, [0, 2], [0, 2], values));
        Assert.Throws<ArgumentException>(() => CsrMatrix.FromArrays(2, [0, 1], [0], [double.PositiveInfinity]));
        Assert.Throws<ArgumentException>(() => a.Multiply(values, values));
        Assert.Throws<ArgumentException>(() => a.MultiplyMany(values, 2, values));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.MultiplyManyParallel(values, 1, values, 0));
    }

    [Fact]
    public void MultiLoadMatchesScalarAcrossSimdTailsAndSkewedEmptyRows()
    {
        var a = CsrMatrix.FromArrays(4, [0, 0, 0, 4, 4, 4, 5, 5], [0, 1, 2, 3, 2], [1, -2, 3, 4, -1]);
        for (int loads = 1; loads <= 19; loads++)
        {
            var x = Enumerable.Range(0, loads * 4).Select(i => i / 11d).ToArray();
            var y = new double[loads * 7];
            var expected = new double[y.Length];
            for (int j = 0; j < loads; j++)
            {
                var v = new double[7];
                a.Multiply([x[j], x[loads + j], x[2 * loads + j], x[3 * loads + j]], v);
                for (int i = 0; i < 7; i++) expected[i * loads + j] = v[i];
            }
            Array.Fill(y, double.NaN);
            a.MultiplyMany(x, loads, y);
            Assert.Equal(expected, y);
            Array.Fill(y, double.NaN);
            a.MultiplyManyParallel(x, loads, y, 3);
            Assert.Equal(expected, y);
        }
    }

    [Fact]
    public void CholeskyZeroIsExactOnTridiagonalAndWorkspaceIsReusable()
    {
        var a = CsrMatrix.FromArrays(3, [0, 2, 5, 7], [0, 1, 0, 1, 2, 1, 2], [2, -1, -1, 2, -1, -1, 2]);
        var solver = new PcgSolver(3);
        var factor = new IncompleteCholeskyZero(a);
        var x = new double[3];
        var report = solver.Solve(a.Multiply, [0, 0, 4], x, factor.Apply);
        Assert.True(report.Converged);
        Assert.Equal(1, report.Iterations);
        Assert.Equal(2, report.MatrixProducts);
        for (int i = 0; i < 3; i++) Assert.Equal(i + 1, x[i], 12);
        report = solver.Solve(a.Multiply, [4, 0, 0], x, new Jacobi(a).Apply);
        Assert.True(report.Converged);
        for (int i = 0; i < 3; i++) Assert.Equal(3 - i, x[i], 12);
        report = solver.Solve(a.Multiply, [0, 0, 0], x);
        Assert.True(report.Converged);
        Assert.Equal(0, report.MatrixProducts);
        Assert.Equal(new double[3], x);
    }

    [Fact]
    public void RefuseBreakdownAndRespectLimits()
    {
        var a = CsrMatrix.FromArrays(2, [0, 1, 2], [0, 1], [-1, 2]);
        var pcg = new PcgSolver(2);
        var x = new double[2];
        Assert.Throws<InvalidOperationException>(() => new Jacobi(a));
        Assert.Throws<InvalidOperationException>(() => new IncompleteCholeskyZero(a));
        new IncompleteCholeskyZero(a, 2).Apply([1, 1], x);
        Assert.Equal(new double[] { 1, 0.25 }, x);
        Assert.Equal(PcgStatus.NonPositiveCurvature, pcg.Solve(a.Multiply, [1, 0], x).Status);
        Assert.Equal(PcgStatus.InvalidPreconditioner, pcg.Solve(a.Multiply, [1, 0], x, a.Multiply).Status);
        Assert.Equal(PcgStatus.NonFinite, pcg.Solve(a.Multiply, [double.NaN, 0], x).Status);
        Assert.Equal(PcgStatus.NonFinite, pcg.Solve(a.Multiply, [double.Epsilon, 0], x).Status);
        Assert.Equal(PcgStatus.IterationLimit, pcg.Solve(a.Multiply, [1, 1], x, maximumIterations: 0).Status);
        Assert.Throws<ArgumentException>(() => pcg.Solve(a.Multiply, x, x));
        Assert.Throws<ArgumentOutOfRangeException>(() => pcg.Solve(a.Multiply, [1, 0], x, relativeTolerance: double.NaN));
    }

    [Fact]
    public void MatrixFreeVerificationRejectsResidualDriftAndRestarts()
    {
        // Force a repeatable drift with an intentionally inconsistent first product.
        int calls = 0;
        void Product(ReadOnlySpan<double> x, Span<double> y) => y[0] = ++calls == 1 ? x[0] : 2 * x[0];
        var solver = new PcgSolver(1);
        var x = new double[1];
        var estimate = solver.Solve(Product, [1], x, restartOnDrift: false);
        Assert.Equal(PcgStatus.RecursiveToleranceOnly, estimate.Status);
        Assert.False(estimate.Converged);
        Assert.Equal(1, estimate.FinalResidual);
        calls = 0;
        var verified = solver.Solve(Product, [1], x);
        Assert.True(verified.Converged);
        Assert.Equal(1, verified.Restarts);
        Assert.Equal(4, verified.MatrixProducts);
        Assert.Equal(0.5, x[0]);
    }
}
