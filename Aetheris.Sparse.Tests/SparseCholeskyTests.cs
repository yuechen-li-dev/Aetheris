namespace Aetheris.Sparse.Tests;

public class SparseCholeskyTests
{
    // 2D Dirichlet Poisson grid: the same operator the solver benchmark uses.
    private static CsrMatrix Grid(int side)
    {
        int n = side * side;
        var builder = new SparseBuilder(n, n);
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int i = y * side + x;
                builder.Add(i, i, 4);
                if (x > 0) builder.Add(i, i - 1, -1);
                if (x < side - 1) builder.Add(i, i + 1, -1);
                if (y > 0) builder.Add(i, i - side, -1);
                if (y < side - 1) builder.Add(i, i + side, -1);
            }
        return builder.Freeze();
    }

    // Random sparse SPD: A = B B' + n I, so every symmetric pattern and value mix is exercised.
    private static CsrMatrix RandomSpd(int n, int seed, int perRow)
    {
        var random = new Random(seed);
        var b = new (int Column, double Value)[n][];
        for (int i = 0; i < n; i++)
            b[i] = Enumerable.Range(0, perRow).Select(_ => (random.Next(n), random.NextDouble() * 2 - 1)).Append((i, 1.0)).ToArray();
        var dense = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double sum = 0;
                foreach (var (ci, vi) in b[i]) foreach (var (cj, vj) in b[j]) if (ci == cj) sum += vi * vj;
                dense[i, j] = sum + (i == j ? n : 0);
            }
        var builder = new SparseBuilder(n, n);
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) if (dense[i, j] != 0) builder.Add(i, j, dense[i, j]);
        return builder.Freeze();
    }

    private static double RelativeResidual(CsrMatrix a, double[] x, double[] b)
    {
        var ax = new double[b.Length];
        a.Multiply(x, ax);
        double r = 0, nb = 0;
        for (int i = 0; i < b.Length; i++) { r += (ax[i] - b[i]) * (ax[i] - b[i]); nb += b[i] * b[i]; }
        return Math.Sqrt(r / nb);
    }

    [Theory]
    [InlineData(SparseOrdering.Natural)]
    [InlineData(SparseOrdering.MinimumDegree)]
    public void SolvesGridAndRandomSpdSystemsToRounding(SparseOrdering ordering)
    {
        foreach (var a in new[] { Grid(1), Grid(2), Grid(17), RandomSpd(60, 3, 3), RandomSpd(150, 11, 5) })
        {
            var b = Enumerable.Range(0, a.RowCount).Select(i => Math.Sin(i + 1.0)).ToArray();
            var x = new double[b.Length];
            SparseCholesky.Factor(a, ordering).Solve(b, x);
            Assert.True(RelativeResidual(a, x, b) < 1e-13, $"{a.RowCount} rows: residual {RelativeResidual(a, x, b):R}");
        }
    }

    [Fact]
    public void MinimumDegreeIsAPermutationAndCutsFillOnAGrid()
    {
        var a = Grid(30);
        var natural = SparseCholesky.Analyze(a, SparseOrdering.Natural);
        var ordered = SparseCholesky.Analyze(a);
        Assert.Equal(Enumerable.Range(0, a.RowCount), ordered.Permutation.ToArray().Order());
        Assert.True(ordered.FactorNonzeros < natural.FactorNonzeros * 0.7,
            $"minimum degree {ordered.FactorNonzeros} against natural {natural.FactorNonzeros}");
        Assert.Equal(SparseCholesky.Analyze(a).Permutation.ToArray(), ordered.Permutation.ToArray());
    }

    [Fact]
    public void RefactorReusesTheAnalysisForNewValues()
    {
        var a = Grid(12);
        var factor = SparseCholesky.Analyze(a);
        var b = Enumerable.Range(0, a.RowCount).Select(i => 1.0 + i % 7).ToArray();
        var x = new double[b.Length];
        foreach (double scale in new[] { 1.0, 3.5, 1e-6 })
        {
            var scaled = CsrMatrix.FromArrays(a.ColumnCount, a.RowOffsets, a.ColumnIndices, a.Values.ToArray().Select(v => v * scale).ToArray());
            factor.Refactor(scaled);
            factor.Solve(b, x);
            Assert.True(RelativeResidual(scaled, x, b) < 1e-13);
        }
    }

    [Fact]
    public void RejectsIndefiniteMatricesAndMismatchedShapes()
    {
        var indefinite = CsrMatrix.FromArrays(2, [0, 2, 4], [0, 1, 0, 1], [1, 2, 2, 1]);
        var error = Assert.Throws<InvalidOperationException>(() => SparseCholesky.Factor(indefinite));
        Assert.Contains("not positive definite", error.Message);
        Assert.Throws<ArgumentException>(() => SparseCholesky.Analyze(CsrMatrix.FromArrays(3, [0, 1], [0], [1])));
        var factor = SparseCholesky.Factor(Grid(3));
        Assert.Throws<ArgumentException>(() => factor.Solve(new double[8], new double[9]));
        Assert.Throws<ArgumentException>(() => factor.Refactor(Grid(2)));
    }
}

public class SparseRowTests
{
    [Fact]
    public void KeepsColumnsSortedAndBehavesLikeASortedMap()
    {
        var row = new SparseRow();
        var reference = new SortedDictionary<int, double>();
        var random = new Random(5);
        for (int step = 0; step < 4000; step++)
        {
            int column = random.Next(200);
            switch (random.Next(4))
            {
                case 0: row.Remove(column, out _); reference.Remove(column); break;
                case 1 when random.Next(50) == 0: row.Clear(); reference.Clear(); break;
                default:
                    double value = random.NextDouble();
                    row[column] = row[column] + value;
                    reference[column] = reference.GetValueOrDefault(column) + value;
                    break;
            }
            Assert.Equal(reference.Count, row.Count);
        }
        Assert.Equal(reference.ToArray(), row.ToArray());
        Assert.Equal(reference.Keys, row.Columns.ToArray());
        Assert.True(row.TryGetValue(reference.Keys.First(), out var first) && first == reference.Values.First());
        Assert.False(row.TryGetValue(-1, out _));
    }

    [Fact]
    public void BuilderRejectsAnOverflowingSumWithoutStoringIt()
    {
        var builder = new SparseBuilder(1, 1);
        builder.Add(0, 0, double.MaxValue);
        Assert.Throws<ArithmeticException>(() => builder.Add(0, 0, double.MaxValue));
        Assert.Equal(double.MaxValue, builder.Freeze()[0, 0]);
    }
}
