using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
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
    public void TemplateSpecializationsPreservePortsStepCacheAndOrderedFailures()
    {
        var source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/Assembly/template-block-pair.firmament"));
        var changed = source.Replace("Width: 12mm", "Width: 14mm", StringComparison.Ordinal);
        var invalid = source.Replace("Distance: 1mm", "Distance: 100mm", StringComparison.Ordinal);
        var (degree, threshold) = (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork);
        try
        {
            KernelParallel.MinimumParallelWork = TimeSpan.Zero;
            using var serial = new FirmamentCompilationSession();
            using var parallel = new FirmamentCompilationSession();
            foreach (var (text, jobs) in new[] { (source, 2), (source, 0), (changed, 2), (invalid, 2), (changed, 0) })
            {
                KernelParallel.MaxDegree = 1;
                var expected = serial.Compile(text);
                KernelParallel.MaxDegree = 4;
                BuildPerfTrace.Start();
                var actual = FirmamentSourceSpelling.WithinCompilation(() => parallel.Compile(text));
                var trace = BuildPerfTrace.Snapshot();
                BuildPerfTrace.Stop();
                Assert.Equal(jobs, trace.Counts.GetValueOrDefault("assembly.template-jobs"));
                Assert.Equal(jobs == 0 ? 0 : 1, trace.Phases.Count(p => p.Name == "assembly.definition-batch"));
                Assert.Equal(expected.Diagnostics.ToArray(), actual.Diagnostics.ToArray());
                Assert.Equal(expected.Reuse!.Definitions.ToArray(), actual.Reuse!.Definitions.ToArray());
                if (text == invalid)
                {
                    Assert.False(actual.IsSuccess);
                    Assert.True(actual.Diagnostics.Count(d => d.Code == "assembly-definition-materialization-failed") >= 2);
                    continue;
                }
                Assert.True(expected.IsSuccess && actual.IsSuccess);
                Assert.Equal(expected.Geometry!.Artifact.DeterministicSha256, actual.Geometry!.Artifact.DeterministicSha256);
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected.Geometry.DefinitionCir),
                    System.Text.Json.JsonSerializer.Serialize(actual.Geometry.DefinitionCir));
                var left = AssemblyIrAp242Exporter.Export(expected);
                var right = AssemblyIrAp242Exporter.Export(actual);
                Assert.True(left.IsSuccess && right.IsSuccess);
                Assert.Equal(left.Value, right.Value);
            }

            // Captured STEP events belong to the caller, including during nested validation.
            using var capture = Step242Importer.CaptureLoopRoleCircularSamplingDiagnostics([]);
            BuildPerfTrace.Start();
            Assert.True(new AssemblyM1Pipeline().Compile(source).IsSuccess);
            var captured = BuildPerfTrace.Snapshot();
            Assert.DoesNotContain(captured.Phases, p => p.Name == "assembly.definition-batch");
            Assert.Contains(captured.Phases, p => p.Name == "step.import-body");
        }
        finally
        {
            BuildPerfTrace.Stop();
            (KernelParallel.MaxDegree, KernelParallel.MinimumParallelWork) = (degree, threshold);
        }
    }

    [Fact]
    public void CachedTemplateFieldsStayWithTheirOwnDimensionsAndFollowPlacement()
    {
        var source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/Assembly/primitive-spacers.firmament"));
        var degree = KernelParallel.MaxDegree;
        try
        {
            KernelParallel.MaxDegree = 4;
            using var session = new FirmamentCompilationSession();
            foreach (var spacing in new[] { 20, 10 })
            {
                var result = session.Compile(source.Replace("[20mm,0mm,0mm]", $"[{spacing}mm,0mm,0mm]", StringComparison.Ordinal));
                Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
                Assert.Equal(spacing == 20 ? 2 : 0, result.Reuse!.RebuiltDefinitions);
                var geometry = result.Geometry!;
                Assert.Equal(2, geometry.DefinitionCir.Count);
                foreach (var occurrence in geometry.Artifact.Instances)
                {
                    var definition = geometry.Artifact.Definitions.Single(d => d.StableId == occurrence.DefinitionArtifactStableId);
                    var field = geometry.DefinitionCir[definition.DefinitionIdentity];
                    Assert.True(field.RuntimeRootIsExportedPrimitive);
                    var root = field.RuntimeRoot!;
                    Assert.Equal(definition.Metrics.Maximum[2], root.Bounds.Max.Z, 8);

                    var local = Transform3D.FromRowMajor(occurrence.WorldTransform.Matrix).Inverse();
                    double Distance(double x) => root.Evaluate(local.Apply(new Point3D(x, 0, 2)));
                    Assert.Equal(spacing / 2d - 5, Distance(spacing / 2d), 8);
                    // From the tangent pose, move both spacers 1 mm toward
                    // each other. The same world point is inside both solids.
                    if (spacing == 10)
                    {
                        var shift = occurrence.Metrics.Minimum[0] < 0 ? 1 : -1;
                        Assert.Equal(-1, Distance(5 - shift), 8);
                    }
                }
            }
        }
        finally { KernelParallel.MaxDegree = degree; }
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
