using Aetheris.FEA.Mechanics;

namespace Aetheris.FEA.Tests;

public sealed class SparseIntegrationTests
{
    [Fact]
    public void DirichletEliminationAndRepeatedAssemblyProduceFreshOperators()
    {
        var k = new SparseSymmetricMatrix(3);
        for (int i = 0; i < 3; i++) k.Add(i, i, 2);
        k.Add(0, 1, -1);
        k.Add(1, 0, -1);
        k.Add(1, 2, -1);
        k.Add(2, 1, -1);
        var original = k.ToCsr();
        double[] rhs = [0, 0, 4];
        k.ApplyDirichlet(new Dictionary<int, double> { [0] = 1 }, rhs);
        Assert.Equal(2, original[0, 0]);
        Assert.Equal(1, k.ToCsr()[0, 0]);

        ISpdPreconditioner[] factors = [new IdentityPreconditioner(3), new JacobiPreconditioner(k),
            new BlockJacobi3Preconditioner(k), new IncompleteCholeskyZeroPreconditioner(k), new CustomIdentity()];
        foreach (var factor in factors)
        {
            var (x, info) = PreconditionedConjugateGradient.Solve(k, rhs, factor);
            Assert.True(info.Converged);
            Assert.Equal(info.Iterations + 1, info.ResidualHistory.Count);
            Assert.Equal(info.ResidualHistory.Count, info.PreconditionedResidualHistory!.Count);
            for (int i = 0; i < 3; i++) Assert.Equal(i + 1, x[i], 12);
            var measured = Math.Sqrt(k.Multiply(x).Select((v, i) => Math.Pow(v - rhs[i], 2)).Sum());
            Assert.Equal(measured, info.RecomputedResidual!.Value);
        }
        k.Add(2, 2, 1);
        var second = PreconditionedConjugateGradient.Solve(k, rhs);
        Assert.Equal(1.8, second.Solution[2], 12);
    }

    private sealed class CustomIdentity : ISpdPreconditioner
    {
        public string Name => "Custom";
        public double[] Apply(IReadOnlyList<double> residual) => residual.ToArray();
    }
}
