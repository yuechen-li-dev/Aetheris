using Aetheris.Sparse;
using System.Diagnostics;

namespace Aetheris.Continuum.Experiments.Attention;

public sealed record ResidualSample(int Iteration, double AbsoluteResidual, double RelativeResidual);

public sealed record LinearSolveResult(
    double[] Solution,
    int Iterations,
    int SparseMatvecs,
    double FinalResidual,
    double RelativeResidual,
    double TotalMilliseconds,
    double SparseMatvecMilliseconds,
    double PreconditionerMilliseconds,
    IReadOnlyList<ResidualSample> ResidualHistory);

public static class ConjugateGradient
{
    public static LinearSolveResult Solve(
        PoissonSystem system,
        ReadOnlySpan<double> rightHandSide,
        IAttentionPreconditioner preconditioner,
        double relativeTolerance = 1e-8,
        int? maximumIterations = null)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(preconditioner);
        if (rightHandSide.Length != system.UnknownCount) throw new ArgumentException("Right-hand side length mismatch.");
        if (preconditioner.Size != system.UnknownCount) throw new ArgumentException("Preconditioner size mismatch.");

        preconditioner.ResetMetrics();
        return Measure(system.Apply, rightHandSide, preconditioner.Apply, relativeTolerance,
            maximumIterations ?? Math.Max(100, 4 * system.PointsPerAxis));
    }

    internal static LinearSolveResult Measure(LinearMap multiply, ReadOnlySpan<double> rhs,
        LinearMap apply, double tolerance, int limit)
    {
        long matrixTicks = 0, preconditionerTicks = 0;
        var x = new double[rhs.Length];
        var solver = new PcgSolver(x.Length);
        var history = new List<ResidualSample>();
        double initial = Norm(rhs);
        var started = Stopwatch.GetTimestamp();
        var result = solver.Solve(Product, rhs, x, Precondition, tolerance, limit, sample =>
            history.Add(new(sample.Iteration, sample.Residual, initial == 0 ? 0 : sample.Residual / initial)));
        if (result.Status is not (PcgStatus.Converged or PcgStatus.IterationLimit))
            throw new InvalidOperationException($"PCG failed at iteration {result.Iterations} ({result.Status}).");
        return new(x, result.Iterations, result.MatrixProducts, result.FinalResidual, result.RelativeResidual,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds, TicksToMilliseconds(matrixTicks),
            TicksToMilliseconds(preconditionerTicks), history);

        void Product(ReadOnlySpan<double> input, Span<double> output)
        {
            long stamp = Stopwatch.GetTimestamp();
            multiply(input, output);
            matrixTicks += Stopwatch.GetTimestamp() - stamp;
        }

        void Precondition(ReadOnlySpan<double> input, Span<double> output)
        {
            long stamp = Stopwatch.GetTimestamp();
            apply(input, output);
            preconditionerTicks += Stopwatch.GetTimestamp() - stamp;
        }
    }

    internal static double Dot(ReadOnlySpan<double> left, ReadOnlySpan<double> right)
    {
        var sum = 0d;
        for (var i = 0; i < left.Length; i++) sum += left[i] * right[i];
        return sum;
    }

    internal static double Norm(ReadOnlySpan<double> value) => Math.Sqrt(Dot(value, value));

    private static double TicksToMilliseconds(long ticks) => 1000d * ticks / Stopwatch.Frequency;
}
