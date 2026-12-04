using Aetheris.Kernel.Core.Execution;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// Work the compiler runs concurrently is pure and taken back in order, so the thread count can change how long a
/// build takes and never what it builds: the same STEP, byte for byte, on one thread or several.
/// </summary>
[Trait("Suite", "Language")]
public sealed class ConcurrentCompilationDeterminismTests
{
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string Build(string path)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(File.ReadAllText(path), Path.GetDirectoryName(path));
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        return built.Value.StepText;
    }

    [Theory]
    [InlineData("ctc-01.firmament")]
    [InlineData("ctc-04.firmament")]
    [InlineData("ctc-05-turned-stack.firmament")]
    public void TheThreadCountNeverChangesTheStep(string fixture)
    {
        var path = Path.Combine(RepositoryRoot(), "fixtures", "Regression", "Decompile", fixture);
        var (degree, threshold) = (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork);
        try
        {
            // Every unit of work goes to the pool when more than one thread is allowed, however small.
            KernelParallel.MinimumParallelWork = TimeSpan.Zero;
            KernelParallel.MaxDegree = 1;
            var reference = Build(path);
            foreach (var threads in new[] { 2, 4 })
            {
                KernelParallel.MaxDegree = threads;
                Assert.True(reference == Build(path), $"{fixture} built different STEP on {threads} threads");
            }
        }
        finally
        {
            (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork) = (degree, threshold);
        }
    }

    [Fact]
    public void ResultsComeBackInOrderAndTheFirstFailureInOrderIsRaised()
    {
        var (degree, threshold) = (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork);
        try
        {
            KernelParallel.MinimumParallelWork = TimeSpan.Zero;
            KernelParallel.MaxDegree = 4;
            var items = Enumerable.Range(0, 200).ToArray();
            Assert.Equal(items.Select(i => i * i), KernelParallel.Map(items, i => i * i));
            var error = Assert.Throws<InvalidOperationException>(() => KernelParallel.Map(items, i =>
                i is 37 or 150 ? throw new InvalidOperationException($"item {i}") : i));
            Assert.Equal("item 37", error.Message);
        }
        finally
        {
            (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork) = (degree, threshold);
        }
    }
}
