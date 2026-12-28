using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class OpenCascadeAssertionTests
{
    private static readonly string Box = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(4, 6, 8).Value).Value;
    private const string Source = """
        include stock: Part = Step("stock.step");
        Assembly Pair {
            <Assembly Pair>
                <Part A = stock> Placement { from: Origin; to: World; } </Part>
                <Part B = stock> Placement { from: Origin; to: World; translateLocal: [5mm,0mm,0mm]; } </Part>
            </Assembly>
            Anchor: Pair;
            Assert OpenCascade Gap { between: [Pair.A,Pair.B] require: clearance >= 1mm tolerance: 0.001mm }
            Assert OpenCascade Clash { between: [A,B] require: noInterference }
        }
        """;

    private static FirmamentProjectSnapshot Project(string source = Source) =>
        new("fit.firmasm", [new("fit.firmasm", source), new("stock.step", Box)]);

    // Deterministic host for checking the compiler boundary. The connector replay uses the real worker.
    private sealed class Boxes(double overlap = 0) : ISolidPairQuery
    {
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public SolidPairMeasurement Measure(BrepBody first, BrepBody second)
        {
            ++Calls;
            static IEnumerable<double> X(BrepBody body) => body.Topology.Vertices.Select(v =>
                body.TryGetVertexPoint(v.Id, out var p) ? p.X : throw new InvalidDataException());
            var a = X(first).Max();
            var b = X(second).Min();
            return new(b - a, overlap, new(a, 0, 0), new(b, 0, 0), "test", "test", "first", "second");
        }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void IncrementalBuildMeasuresPlacedBodiesOncePerPairAndChecksAgainAfterMove()
    {
        using var compiler = new FirmamentCompilationSession();
        var sessions = new List<Boxes>();
        using var provider = AssemblyOpenCascade.Use(() => { var query = new Boxes(); sessions.Add(query); return query; });
        var initial = compiler.CompileProject(Project());
        Assert.True(initial.IsSuccess, string.Join(" | ", initial.Diagnostics.Select(d => d.Message)));
        Assert.Equal(2, initial.Ir!.OpenCascadeAssertions.Count);
        Assert.All(initial.Ir.OpenCascadeAssertions, r => Assert.Equal("Passed", r.Status));
        var revised = Source.Replace("5mm,", "4.9mm,");
        var moved = compiler.CompileProject(Project(revised));
        Assert.False(moved.IsSuccess);
        var failure = Assert.Single(moved.Diagnostics, d => d.Code == "assembly-occt-clearance");
        Assert.StartsWith("Assert OpenCascade Gap", revised[failure.SourceSpan!.Start..]);
        var gap = Assert.Single(moved.Ir!.OpenCascadeAssertions, r => r.Name == "Gap");
        Assert.Equal(0.9, gap.Measurement!.DistanceMm, 8);
        Assert.Equal("Failed", gap.Status);
        Assert.Equal("Passed", Assert.Single(moved.Ir.OpenCascadeAssertions, r => r.Name == "Clash").Status);
        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, query => { Assert.True(query.Disposed); Assert.Equal(1, query.Calls); });
    }

    [Fact]
    public void ImportedSubassemblyChecksEachPlacedPair()
    {
        const string root = """
            include pair: Subassembly = Firmament("pair").Pair;
            Assembly Fixture {
                <Assembly Fixture>
                    <Assembly Left = pair> Placement { from: Origin; to: World; } </Assembly>
                    <Assembly Right = pair> Placement { from: Origin; to: World; translateLocal: [20mm,0mm,0mm]; } </Assembly>
                </Assembly>
                Anchor: Fixture;
            }
            """;
        using var provider = AssemblyOpenCascade.Use(() => new Boxes());
        var result = new AssemblyM1Pipeline().CompileProject(new("main.firmasm", [
            new("main.firmasm", root), new("stock.step", Box),
            new("pair.firmament", Source.Replace("Assembly Pair {", "Subassembly Pair {"))]));
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var checks = result.Ir!.OpenCascadeAssertions;
        Assert.Equal(4, checks.Count);
        Assert.Contains(checks, r => r.Name == "Fixture.Right.Gap" && r.Measurement?.FirstWitness?.X == 22);
        Assert.All(checks, r => Assert.Equal("pair.firmament", r.SourceSpan?.Source));
    }

    [Fact]
    public void NoProviderAndNonfiniteEvidenceCannotPass()
    {
        var pipeline = new AssemblyM1Pipeline();
        var missing = pipeline.CompileProject(Project());
        Assert.False(missing.IsSuccess);
        Assert.Contains(missing.Diagnostics, d => d.Code == "assembly-occt-unavailable");
        using var provider = AssemblyOpenCascade.Use(() => new Boxes(double.NaN));
        var invalid = pipeline.CompileProject(Project());
        Assert.False(invalid.IsSuccess);
        Assert.All(invalid.Ir!.OpenCascadeAssertions, r => Assert.Equal("Unresolved", r.Status));
    }

    [Fact]
    public void PositiveVolumeAlwaysOverridesDistanceAndTolerance()
    {
        using var provider = AssemblyOpenCascade.Use(() => new Boxes(0.00001));
        var result = new AssemblyM1Pipeline().CompileProject(Project());
        Assert.False(result.IsSuccess);
        Assert.Equal(2, result.Diagnostics.Count(d => d.Code == "assembly-occt-interference"));
    }

    [Theory]
    [InlineData("Pair.B", "Pair.Missing", "assembly-occt-unresolved")]
    [InlineData("Pair.B", "BExtra", "assembly-occt-unresolved")]
    [InlineData("Pair.B", "A", "assembly-occt-invalid")]
    [InlineData(">= 1mm", ">= 1deg", "assembly-occt-invalid")]
    [InlineData(">= 1mm", ">= -1mm", "assembly-occt-invalid")]
    [InlineData(">= 1mm", "<= 1mm", "assembly-occt-invalid")]
    [InlineData("0.001mm", "1mm", "assembly-occt-invalid")]
    [InlineData("0.001mm", "0.001mm typo: true", "assembly-occt-invalid")]
    [InlineData("0.001mm", "0.001mm tolerance: 0mm", "assembly-occt-invalid")]
    [InlineData("Clash", "Gap", "assembly-occt-invalid")]
    [InlineData("Assert OpenCascade", "Assert.Near OpenCascade", "assembly-occt-invalid")]
    public void BadInputsFailClosed(string from, string to, string code)
    {
        using var provider = AssemblyOpenCascade.Use(() => new Boxes());
        var result = new AssemblyM1Pipeline().CompileProject(Project(Source.Replace(from, to)));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.SourceSpan != null);
    }
}
