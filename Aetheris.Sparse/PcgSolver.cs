namespace Aetheris.Sparse;

/// <summary>Overwrite all of destination. Source and destination are disjoint.</summary>
public delegate void LinearMap(ReadOnlySpan<double> source, Span<double> destination);

public enum PcgStatus { NotStarted, Converged, RecursiveToleranceOnly, IterationLimit, NonPositiveCurvature, InvalidPreconditioner, NonFinite }

public readonly record struct PcgResult(PcgStatus Status, int Iterations, int MatrixProducts,
    double InitialResidual, double FinalResidual, int Restarts)
{
    public bool Converged => Status == PcgStatus.Converged;
    public double RelativeResidual => InitialResidual == 0 ? 0 : FinalResidual / InitialResidual;
}

public readonly record struct PcgSample(int Iteration, double Residual, double PreconditionedResidual);

/// <summary>Zero-start PCG for SPD operators. Reuse sequentially. Each concurrent solve needs its own workspace.</summary>
public sealed class PcgSolver
{
    private readonly double[] r, z, p, ap;

    public PcgSolver(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        r = new double[size];
        z = new double[size];
        p = new double[size];
        ap = new double[size];
    }

    /// <summary>Recheck b - A*x on stopping. If restartOnDrift is false, return
    /// RecursiveToleranceOnly when the recursive estimate alone met the target.
    /// Observing the terminal sample adds one preconditioner application for its norm.</summary>
    public PcgResult Solve(LinearMap multiply, ReadOnlySpan<double> rhs, Span<double> x,
        LinearMap? precondition = null, double relativeTolerance = 1e-9,
        int? maximumIterations = null, Action<PcgSample>? observe = null, bool restartOnDrift = true)
    {
        ArgumentNullException.ThrowIfNull(multiply);
        if (x.Length != r.Length || rhs.Length != r.Length || rhs.Overlaps(x))
            throw new ArgumentException("Expected disjoint vectors matching the workspace.");
        if (!(relativeTolerance > 0 && relativeTolerance < 1))
            throw new ArgumentOutOfRangeException(nameof(relativeTolerance));
        int limit = maximumIterations ?? Math.Max(100, checked(4 * r.Length));
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        x.Clear();
        rhs.CopyTo(r);
        double initial = Norm(r);
        if (!double.IsFinite(initial)) return new(PcgStatus.NonFinite, 0, 0, initial, initial, 0);
        if (initial == 0)
        {
            observe?.Invoke(new(0, 0, 0));
            return new(PcgStatus.Converged, 0, 0, 0, 0, 0);
        }

        int products = 0, restarts = 0;
        double previous = 0, residual = initial;
        for (int step = 0; ; step++)
        {
            bool restart = step == 0;
            double measured = residual;
            // A recursive residual can drift far below ||b - A*x|| on thin-wall systems.
            // Restart from the measured error if the proposed stop was premature.
            if (step != 0 && (residual / initial <= relativeTolerance || step == limit))
            {
                multiply(x, ap);
                products++;
                for (int i = 0; i < r.Length; i++) ap[i] = rhs[i] - ap[i];
                measured = Norm(ap);
                if (restartOnDrift)
                {
                    residual = measured;
                    ap.CopyTo(r, 0);
                    if (measured / initial > relativeTolerance && step < limit)
                    {
                        restart = true;
                        restarts++;
                    }
                }
            }
            if (!double.IsFinite(measured))
                return new(PcgStatus.NonFinite, step, products, initial, measured, restarts);

            bool done = residual / initial <= relativeTolerance || step == limit;
            double rz = 0;
            if (!done || observe is not null)
            {
                if (precondition is null) r.CopyTo(z, 0);
                else precondition(r, z);
                rz = Dot(r, z);
                observe?.Invoke(new(step, residual, Math.Sqrt(rz)));
            }
            if (done)
            {
                var status = measured / initial <= relativeTolerance ? PcgStatus.Converged
                    : residual / initial <= relativeTolerance ? PcgStatus.RecursiveToleranceOnly
                    : PcgStatus.IterationLimit;
                return new(status, step, products, initial, measured, restarts);
            }
            if (!double.IsFinite(rz) || rz <= 0)
                return new(double.IsFinite(rz) ? PcgStatus.InvalidPreconditioner : PcgStatus.NonFinite,
                    step, products, initial, residual, restarts);
            if (restart) z.CopyTo(p, 0);
            else
            {
                double beta = rz / previous;
                for (int i = 0; i < p.Length; i++) p[i] = z[i] + beta * p[i];
            }
            previous = rz;
            multiply(p, ap);
            products++;
            double curvature = Dot(p, ap);
            if (!double.IsFinite(curvature) || curvature <= 0)
                return new(double.IsFinite(curvature) ? PcgStatus.NonPositiveCurvature : PcgStatus.NonFinite,
                    step, products, initial, residual, restarts);
            double alpha = rz / curvature;
            if (!double.IsFinite(alpha))
                return new(PcgStatus.NonFinite, step, products, initial, residual, restarts);
            for (int i = 0; i < r.Length; i++)
            {
                x[i] += alpha * p[i];
                r[i] -= alpha * ap[i];
            }
            residual = Norm(r);
        }
    }

    private static double Dot(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        double sum = 0;
        for (int i = 0; i < x.Length; i++) sum += x[i] * y[i];
        return sum;
    }

    private static double Norm(ReadOnlySpan<double> x)
    {
        double sum = Dot(x, x);
        if (sum != 0) return Math.Sqrt(sum);
        // Avoid accepting a nonzero RHS or residual when squaring underflows.
        foreach (double value in x) if (value != 0) return double.NaN;
        return 0;
    }
}
