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

    // Three unknowns per node of a box of nodes, coupled to all 26 neighbours, as a solid's stiffness is.
    private static (CsrMatrix Matrix, int[][] Elements, (double X, double Y, double Z)[] Centres) Solid(int nx, int ny, int nz)
    {
        int n = nx * ny * nz;
        var builder = new SparseBuilder(3 * n, 3 * n);
        // Cells of eight nodes, or of four in a single layer.
        var cells = (from z in Enumerable.Range(0, Math.Max(1, nz - 1)) from y in Enumerable.Range(0, ny - 1) from x in Enumerable.Range(0, nx - 1) select (X: x, Y: y, Z: z)).ToArray();
        var elements = cells.Select(c => (from z in Enumerable.Range(c.Z, Math.Min(2, nz)) from y in Enumerable.Range(c.Y, 2) from x in Enumerable.Range(c.X, 2) select x + nx * (y + ny * z)).ToArray()).ToArray();
        for (int i = 0; i < n; i++)
        {
            int x = i % nx, y = i / nx % ny, z = i / nx / ny;
            for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                if (x + dx < 0 || x + dx >= nx || y + dy < 0 || y + dy >= ny || z + dz < 0 || z + dz >= nz) continue;
                int j = i + dx + nx * (dy + ny * dz);
                for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++)
                    builder.Add(3 * i + a, 3 * j + b, i == j ? a == b ? 30 : 1 : (a == b ? -.3 : .1) * (1 + (i + j) % 5 * .1));
            }
        }
        return (builder.Freeze(), elements, cells.Select(c => ((double)c.X, (double)c.Y, (double)c.Z)).ToArray());
    }

    [Fact]
    public void AnElementOrderSolvesASolidWithLessWorkThanMinimumDegree()
    {
        var (a, elements, centres) = Solid(24, 14, 5);
        var degree = SparseCholesky.Analyze(a, blockSize: 3);
        var cells = SparseCholesky.Analyze(a, 3, elements, centres);
        Assert.Equal(Enumerable.Range(0, a.RowCount), cells.Permutation.ToArray().Order());
        Assert.True(cells.FactorOperations < degree.FactorOperations, $"cells {cells.FactorOperations:E2} against minimum degree {degree.FactorOperations:E2}");
        var b = Enumerable.Range(0, a.RowCount).Select(i => Math.Cos(i)).ToArray();
        var x = new double[b.Length];
        foreach (var factor in new[] { degree, cells, SparseCholesky.Analyze(a), SparseCholesky.Analyze(a, SparseOrdering.Natural, 3) })
        {
            factor.Refactor(a);
            factor.Solve(b, x);
            Assert.True(RelativeResidual(a, x, b) < 1e-13, $"{RelativeResidual(a, x, b):R}");
        }
    }

    // Coincident elements leave no plane to cut along, and rows without neighbours have nothing below them.
    [Fact]
    public void AnElementOrderHandlesCoincidentElementsAndLooseRows()
    {
        var (a, elements, centres) = Solid(12, 9, 1);
        var x = new double[a.RowCount];
        var b = Enumerable.Repeat(1.0, a.RowCount).ToArray();
        var factor = SparseCholesky.Analyze(a, 3, elements, new (double, double, double)[centres.Length]);
        factor.Refactor(a);
        factor.Solve(b, x);
        Assert.True(RelativeResidual(a, x, b) < 1e-13);
        var loose = CsrMatrix.FromArrays(3, [0, 1, 2, 3], [0, 1, 2], [2, 4, 8]);
        SparseCholesky.Factor(loose, blockSize: 3).Solve([2, 4, 8], x.AsSpan(0, 3));
        Assert.All(x[..3], value => Assert.Equal(1, value, 1e-14));
        Assert.Throws<ArgumentException>(() => SparseCholesky.Analyze(a, blockSize: 5));
        Assert.Throws<ArgumentException>(() => SparseCholesky.Analyze(a, 3, elements, centres[..7]));
    }

    [Fact]
    public void RepeatedFactorizationsAgreeToTheLastBit()
    {
        var (a, elements, centres) = Solid(20, 20, 6);
        var b = Enumerable.Range(0, a.RowCount).Select(i => Math.Sin(i)).ToArray();
        double[] Once() { var f = SparseCholesky.Analyze(a, 3, elements, centres); f.Refactor(a); var x = new double[b.Length]; f.Solve(b, x); return x; }
        Assert.Equal(Once(), Once());
    }

    // An order that leaves out part of the matrix's couplings is a poor one, not a wrong one.
    [Fact]
    public void ElementsNeedNotCoverTheMatrix()
    {
        var (a, elements, centres) = Solid(8, 6, 5);
        var factor = SparseCholesky.Analyze(a, 3, elements[..40], centres[..40]);
        factor.Refactor(a);
        var b = Enumerable.Range(0, a.RowCount).Select(i => Math.Cos(i)).ToArray();
        var x = new double[b.Length];
        factor.Solve(b, x);
        Assert.Equal(Enumerable.Range(0, a.RowCount), factor.Permutation.ToArray().Order());
        Assert.True(RelativeResidual(a, x, b) < 1e-13);
    }

    [Fact]
    public void ARowTakesSortedValuesAsItWouldOneByOne()
    {
        var random = new Random(3);
        for (int round = 0; round < 200; round++)
        {
            var together = new SparseRow(); var alone = new SparseRow();
            for (int pass = 0; pass < 5; pass++)
            {
                var columns = Enumerable.Range(0, 60).Where(_ => random.Next(4) == 0).ToArray();
                var values = columns.Select(_ => random.Next(6) == 0 ? 0 : random.NextDouble() - .5).ToArray();
                Assert.True(together.AddSorted(columns, values, 1e-30));
                for (int i = 0; i < columns.Length; i++) if (values[i] != 0) alone.Add(columns[i], values[i]);
            }
            Assert.Equal(alone.ToArray(), together.ToArray());
        }
        var row = new SparseRow();
        row.AddSorted([1, 4], [1, 2]);
        Assert.False(row.AddSorted([4], [double.NaN]));
        Assert.False(row.AddSorted([2], [double.PositiveInfinity]));
    }

    [Fact]
    public void TheFailingPivotIsNamedInTheOriginalNumbering()
    {
        var (a, elements, centres) = Solid(7, 6, 5);
        var values = a.Values.ToArray();
        for (int e = a.RowOffsets[100]; e < a.RowOffsets[101]; e++) if (a.ColumnIndices[e] == 100) values[e] = -5;
        var bad = CsrMatrix.FromArrays(a.ColumnCount, a.RowOffsets, a.ColumnIndices, values);
        var factor = SparseCholesky.Analyze(bad, 3, elements, centres);
        Assert.Contains("at row 100 ", Assert.Throws<InvalidOperationException>(() => factor.Refactor(bad)).Message);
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
