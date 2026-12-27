using System.Diagnostics;
using System.Globalization;
using Aetheris.Sparse;
using CSparse.Double.Factorization;
using MathNet.Numerics.LinearAlgebra.Double;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int width = args.Length == 0 ? 64 : int.Parse(args[0]);
int n = checked(width * width);
const double tolerance = 1e-9;
var builder = new SparseBuilder(n, n);
#if BASELINE
var old = new Aetheris.FEA.Mechanics.SparseSymmetricMatrix(n);
#endif
var triples = new List<(int, int, double)>();
void Add(int i, int j, double v)
{
    builder.Add(i, j, v);
    triples.Add((i, j, v));
#if BASELINE
    old.Add(i, j, v);
#endif
}
for (int i = 0; i < n; i++)
{
    Add(i, i, 4);
    if (i >= width) Add(i, i - width, -1);
    if (i % width != 0) Add(i, i - 1, -1);
    if (i % width != width - 1) Add(i, i + 1, -1);
    if (i + width < n) Add(i, i + width, -1);
}
var a = builder.Freeze();
if (args.Contains("--blocks"))
{
    Console.WriteLine($"rows={n}, lanes={System.Numerics.Vector<double>.Count}, cores={Environment.ProcessorCount}");
    Console.WriteLine("operation,median_ms,calling_thread_bytes,steps,relative_residual");
    foreach (int loads in new[] { 4, 8, 16 })
    {
        var cases = new double[loads][];
        var outputs = new double[loads][];
        var block = new double[n * loads];
        var answer = new double[n * loads];
        for (int j = 0; j < loads; j++)
        {
            cases[j] = new double[n];
            outputs[j] = new double[n];
            for (int i = 0; i < n; i++) block[i * loads + j] = cases[j][i] = (i + 3 * j) % 13 / 13d;
        }
        void Verify()
        {
            for (int j = 0; j < loads; j++)
                for (int i = 0; i < n; i++)
                    if (answer[i * loads + j] != outputs[j][i]) throw new Exception("Block mismatch.");
        }
        int batch = Math.Clamp(65536 / n, 2, 16);
        Measure($"{loads} separate", () =>
        {
            for (int j = 0; j < loads; j++) a.Multiply(cases[j], outputs[j]);
        }, batch);
        Measure($"{loads} packed", () => a.MultiplyMany(block, loads, answer), batch);
        Verify();
        Array.Fill(answer, double.NaN);
        Measure($"{loads} packed 4 workers", () => a.MultiplyManyParallel(block, loads, answer, 4), batch);
        Verify();
    }
    return;
}
var rhs = Enumerable.Range(0, n).Select(i => 1 + i % 13 / 13d).ToArray();
var x = new double[n];
var y = new double[n];
var check = new double[n];
var solver = new PcgSolver(n);
LinearMap multiply = a.Multiply;
LinearMap jacobi = new Jacobi(a).Apply;
LinearMap ic = new IncompleteCholeskyZero(a).Apply;
// A equals A^T here, so the CSR arrays also describe the CSC matrix.
var cs = new CSparse.Double.SparseMatrix(n, n, a.Values.ToArray(), a.ColumnIndices.ToArray(), a.RowOffsets.ToArray());
var math = SparseMatrix.OfIndexed(n, n, triples);
var input = new DenseVector(rhs);
var output = new DenseVector(y);
CSparse.Double.Factorization.SparseCholesky Factor() => CSparse.Double.Factorization.SparseCholesky.Create(cs, CSparse.ColumnOrdering.MinimumDegreeAtPlusA);
var cholesky = Factor();
Console.WriteLine($"Poisson {width}x{width}, n={n}, nnz={a.Nonzeros}, relative target={tolerance:G}");
Console.WriteLine("operation,median_ms,bytes_per_call,steps,relative_residual");
Measure("freeze", () => GC.KeepAlive(builder.Freeze()));
Measure("IC0 setup", () => GC.KeepAlive(new IncompleteCholeskyZero(a)));
Measure("CSparse Cholesky setup", () => GC.KeepAlive(Factor()));
Measure("Aetheris Cholesky analyze (minimum degree)", () => GC.KeepAlive(Aetheris.Sparse.SparseCholesky.Analyze(a)));
var own = Aetheris.Sparse.SparseCholesky.Analyze(a);
Measure("Aetheris Cholesky refactor", () => own.Refactor(a));
Console.WriteLine($"factor nonzeros: Aetheris {own.FactorNonzeros}, CSparse {cholesky.NonZerosCount}, natural order {Aetheris.Sparse.SparseCholesky.Analyze(a, SparseOrdering.Natural).FactorNonzeros}");
void Product(string name, Action action, int batch = 128)
{
    Measure(name, action, batch);
    Array.Clear(check);
    foreach (var (i, j, value) in triples) check[i] += value * rhs[j];
    for (int i = 0; i < n; i++)
        if (!(Math.Abs(check[i] - y[i]) < 1e-12)) throw new Exception(name);
}
Product("CSR multiply", () => multiply(rhs, y));
Product("CSparse multiply", () => cs.Multiply(rhs, y));
Product("MathNet multiply", () => math.Multiply(input, output));
#if BASELINE
Product("old FEA multiply", () => old.Multiply(rhs).CopyTo(y, 0), 8);
Solve("old FEA Jacobi PCG", () =>
{
    var run = Aetheris.FEA.Mechanics.PreconditionedConjugateGradient.Solve(old, rhs, tolerance);
    run.Solution.CopyTo(x, 0);
    return run.Convergence.Iterations;
});
#endif
Solve("Jacobi PCG", () => solver.Solve(multiply, rhs, x, jacobi, tolerance).Iterations);
Solve("IC0 PCG", () => solver.Solve(multiply, rhs, x, ic, tolerance).Iterations);
Solve("CSparse factored solve", () => { cholesky.Solve(rhs, x); return 0; });
Solve("Aetheris factored solve", () => { own.Solve(rhs, x); return 0; });

void Solve(string name, Func<int> action)
{
    int iterations = 0;
    Measure(name, () => iterations = action(), 1, () =>
    {
        rhs.CopyTo(check, 0);
        foreach (var (i, j, value) in triples) check[i] -= value * x[j];
        double relative = Math.Sqrt(check.Sum(t => t * t) / rhs.Sum(t => t * t));
        if (!(relative <= tolerance)) throw new Exception($"{name} residual {relative}.");
        return $",{iterations},{relative:E4}";
    });
}

static void Measure(string name, Action action, int batch = 1, Func<string>? detail = null)
{
    action();
    var times = new double[5];
    long bytes = 0;
    for (int i = 0; i < times.Length; i++)
    {
        long start = Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < batch; k++) action();
        bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds / batch;
    }
    Array.Sort(times);
    Console.WriteLine($"{name},{times[2]:F6},{bytes / (batch * times.Length)}{detail?.Invoke() ?? ",,"}");
}
