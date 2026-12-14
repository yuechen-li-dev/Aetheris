using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

// The scheduler limits and build trace are process-wide.
[CollectionDefinition("AssemblyScheduling", DisableParallelization = true)]
[Trait("Suite", "Assembly")]
public sealed class AssemblySchedulingCollection;

[Collection("AssemblyScheduling")]
[Trait("Suite", "Assembly")]
public sealed class ParallelAssemblyTests
{
    private static string Planetary => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/AssemblyInterfaces/planetary-engagement.firmament"));

    [Fact]
    public void IsolatedGearJobsMatchSerialGeometryExportsDiagnosticsAndReuse()
    {
        var source = Planetary;
        var edited = source.Replace("BoreDiameter: 14mm", "BoreDiameter: 16mm", StringComparison.Ordinal);
        var two = edited.Replace("Backlash: 0.12mm Phase:", "Backlash: 0.13mm Phase:", StringComparison.Ordinal)
            .Replace("BoreDiameter: 16mm", "BoreDiameter: 15mm", StringComparison.Ordinal);
        var invalid = source.Replace("Phase: 10deg", "Phase: 0deg", StringComparison.Ordinal);
        var (degree, threshold) = (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork);
        try
        {
            KernelParallel.MinimumParallelWork = TimeSpan.Zero;
            using var serial = new FirmamentCompilationSession();
            using var parallel = new FirmamentCompilationSession();
            foreach (var (text, jobs) in new[] { (source, 3), (edited, 0), (edited, 0), (two, 2), (invalid, 2), (source, 0) })
            {
                KernelParallel.MaxDegree = 1;
                var expected = serial.Compile(text);
                KernelParallel.MaxDegree = 4;
                BuildPerfTrace.Start();
                var actual = parallel.Compile(text);
                var counts = BuildPerfTrace.Snapshot().Counts;
                BuildPerfTrace.Stop();
                Assert.Equal(jobs, counts.GetValueOrDefault("assembly.gear-jobs"));
                Assert.Equal(expected.Reuse!.Definitions.ToArray(), actual.Reuse!.Definitions.ToArray());
                Assert.Equal(expected.Diagnostics.ToArray(), actual.Diagnostics.ToArray());
                Assert.Equal(expected.IsSuccess, actual.IsSuccess);
                if (text == invalid)
                {
                    Assert.False(actual.IsSuccess);
                    Assert.Equal(6, actual.Diagnostics.Count(d => d.Code == "firmament-gear-engagement-mismatch"));
                    continue;
                }
                Assert.True(actual.IsSuccess, string.Join("\n", actual.Diagnostics));
                Assert.Equal(expected.Geometry!.Artifact.DeterministicSha256, actual.Geometry!.Artifact.DeterministicSha256);
                if (jobs == 0) continue;
                var left = AssemblyIrAp242Exporter.Export(expected);
                var right = AssemblyIrAp242Exporter.Export(actual);
                Assert.True(left.IsSuccess && right.IsSuccess);
                Assert.Equal(left.Value, right.Value);
            }
        }
        finally
        {
            BuildPerfTrace.Stop();
            (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork) = (degree, threshold);
        }
    }

    [Fact]
    public void DomainCallbacksRemainOnTheCallerInStableDefinitionOrder()
    {
        var caller = Environment.CurrentManagedThreadId;
        var visited = new List<string>();
        var result = new AssemblyM1Pipeline().Compile(Planetary, domainMaterializer: (name, _, _, _) =>
        {
            Assert.Equal(caller, Environment.CurrentManagedThreadId);
            visited.Add(name);
            return null;
        });
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "Ring", "Satellite", "Sun" }, visited);
    }

    [Fact]
    public void EstimatedBatchReportsTheFirstExceptionInInputOrder()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            KernelParallel.Map(new[] { 0, 1, 2 }, int (int index) =>
            {
                if (index == 0) return 0;
                throw new InvalidOperationException($"failure-{index}");
            }, TimeSpan.FromSeconds(1)));
        Assert.Equal("failure-1", exception.Message);
    }
}
