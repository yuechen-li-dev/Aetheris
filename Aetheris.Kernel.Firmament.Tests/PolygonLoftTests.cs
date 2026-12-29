using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class PolygonLoftTests
{
    private static readonly SectionPoint2D[] Triangle = [new(0,0), new(4,0), new(0,4)];
    private static readonly SectionPoint2D[] Square = [new(0,0), new(4,0), new(4,4), new(0,4)];

    [Fact]
    public void LoftAndChainExportTheSameSixFaceBody()
    {
        var file = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Loft/triangle-to-square.firmament");
        var authored = SectionChainAuthoringParser.Compile(file);
        Assert.True(authored.IsSuccess, string.Join(" | ", authored.Diagnostics));
        var match = Assert.IsType<PolygonLoftMatch>(authored.Materialization!.PolygonMatch);
        Assert.Equal(4, match.Strips.Count);
        Assert.Equal(.5, match.Strips[1].SourceTo);
        var step = FirmamentBuildAndExport.CompileSource(file);
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(step.Value.StepText).Value;
        Assert.Equal(6, body.Topology.Faces.Count());
        Check(body, 36);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void StartAndTraversalDoNotChooseTheSolid(bool descending, bool split)
    {
        SectionPoint2D[] upper = split ? [Square[0], new(2,0), .. Square[1..]] : Square;
        for (int i = 0; i < 3; i++)
        for (int j = 0; j < upper.Length; j++)
        {
            var a = Station("A", 0, [.. Triangle[i..], .. Triangle[..i]]);
            var b = Station("B", 3, [.. upper[j..], .. upper[..j]]);
            var chain = descending ? Chain(b, a) : Chain(a, b);
            var built = SectionChainMaterializer.Materialize(chain);
            Assert.True(built.IsSuccess, $"{i} {j}: " + string.Join(" | ", built.Diagnostics));
            Assert.Same(chain, built.Chain);
            Assert.Equal(upper.Length, built.PolygonMatch!.Strips.Count);
            Check(built.Body!, 36);
            var step = Step242Exporter.ExportBody(built.Body!);
            Assert.True(step.IsSuccess);
            Check(Step242Importer.ImportBody(step.Value).Value, 36);
        }
    }

    [Fact]
    public void ClockwiseAndBeveledCorners()
    {
        var octagon = Station("B", 3, [new(0,1), new(0,3), new(1,4), new(3,4), new(4,3), new(4,1), new(3,0), new(1,0)]);
        var built = SectionChainMaterializer.Materialize(Chain(Station("A", 0, Square), octagon));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics));
        Assert.True(built.PolygonMatch!.TargetReversed);
        Check(built.Body!, 45);
    }

    [Fact]
    public void TwoIndependentSymmetriesRequireBothCorrespondRows()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Loft/anchored-octagon-to-decagon.firmament");
        var partial = SectionChainAuthoringParser.Compile(source.Replace("Vertex1_Vertex2 -> Vertex2_Vertex3", ""));
        Assert.False(partial.IsSuccess);
        Assert.Null(partial.Materialization?.Body);
        Assert.Contains(partial.Diagnostics, d => d.StartsWith("section-chain-correspondence-ambiguous:"));
        var resolved = SectionChainAuthoringParser.Compile(source);
        Assert.True(resolved.IsSuccess, string.Join(" | ", resolved.Diagnostics));
        var strips = resolved.Materialization!.PolygonMatch!.Strips;
        foreach (var (u, v) in new[] { ("Vertex0_Vertex1", "Vertex0_Vertex1"), ("Vertex1_Vertex2", "Vertex2_Vertex3") })
            Assert.Contains(strips, s => s.Source == u && s.Target == v && s.SourceFrom == 0 && s.TargetFrom == 0);
    }

    [Fact]
    public void AmbiguousPairRequiresAnAuthoredAnchor()
    {
        var a = Station("A", 0, Regular(4));
        var b = Station("B", 10, Regular(7, Math.PI / 7, .4));
        var chain = Chain(a,b);
        var ambiguous = SectionChainMaterializer.Materialize(chain);
        Assert.Null(ambiguous.Body);
        Assert.Contains(ambiguous.Diagnostics, d => d.Code == "section-chain-correspondence-ambiguous");
        var pinned = SectionChainMaterializer.Materialize(chain with
        {
            Sections = [a with { Profile = a.Profile with { ExplicitSeam = true } }, b]
        });
        Assert.True(pinned.IsSuccess, string.Join(" | ", pinned.Diagnostics));
        var first = pinned.PolygonMatch!.Strips[0];
        Assert.Equal(("e0", 0d, "e0", 0d), (first.Source, first.SourceFrom, first.Target, first.TargetFrom));
        var missing = SectionChainMaterializer.Materialize(chain with
        {
            Correspondence = [new("A", "B", [new("e0", "gone")])]
        });
        Assert.Null(missing.Body);
        Assert.Contains(missing.Diagnostics, d => d.Code == "section-chain-correspondence-anchor-invalid");
    }

    [Theory]
    [InlineData(5, 0, false)]
    [InlineData(6, 1, true)]
    public void ProjectedStartInsideAnEdgeDoesNotLoseTheClosingStrip(int count, int phase, bool fallback)
    {
        var lower = Regular(3);
        var upper = Regular(count, phase * Math.PI / count, .4);
        PolygonLoftMatch? baseline = null;
        for (int i = 0; i < lower.Length; i++)
        for (int j = 0; j < upper.Length; j++)
        {
            var a = Station("A", 0, [.. lower[i..], .. lower[..i]]);
            var b = Station("B", 10, [.. upper[j..], .. upper[..j]]);
            var result = SectionChainMaterializer.Materialize(Chain(a,b));
            Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
            var match = result.PolygonMatch!;
            baseline ??= match;
            Assert.Equal(fallback, match.UnitBoxFallback);
            Assert.Equal(baseline.Strips.Count, match.Strips.Count);
            Assert.Equal(baseline.Cost, match.Cost, 10);
        }
    }

    private static SectionPoint2D[] Regular(int n, double phase = 0, double ratio = 1) =>
        Enumerable.Range(0,n).Select(i => 2 * Math.PI * i / n + phase)
            .Select(t => new SectionPoint2D(10 * Math.Cos(t), 10 * ratio * Math.Sin(t))).ToArray();

    [Fact]
    public void MovingNotchesCrossBetweenSamplePlanesDespiteUnturnedEdges()
    {
        // The two .2-wide notches overlap near t=.2 but miss at 0, .25, .5, .75 and 1.
        static SectionPoint2D[] Notched(double bottom, double top) =>
            [new(0,0), new(bottom,0), new(bottom,6), new(bottom+.2,6), new(bottom+.2,0),
             new(12,0), new(12,10), new(top+.2,10), new(top+.2,4), new(top,4), new(top,10), new(0,10)];
        var a = Station("A", 0, Notched(3,5));
        var b = Station("B", 3, Notched(9,1));
        var bad = SectionChainMaterializer.Materialize(Chain(a, b));
        Assert.Null(bad.Body);
        Assert.Contains(bad.Diagnostics, d => d.Code == "section-chain-transition-foldover" && d.Message.Contains("t="));
        var good = SectionChainMaterializer.Materialize(Chain(a, Station("B", 3, Notched(8,10))));
        Assert.True(good.IsSuccess, string.Join(" | ", good.Diagnostics));
    }

    [Fact]
    public void CrossedPinsAreNeverDiscarded()
    {
        var a = Station("A", 0, Triangle);
        var b = Station("B", 3, Square);
        var chain = Chain(a, b) with { Correspondence = [new("A", "B", [new("e0","e0"), new("e1","e3"), new("e2","e1")])] };
        var built = SectionChainMaterializer.Materialize(chain);
        Assert.Null(built.Body);
        Assert.Contains(built.Diagnostics, d => d.Code == "section-chain-transition-foldover");
    }

    private static SectionChain Chain(Section a, Section b) =>
        new("test", [a,b], [], SectionTransitionPolicy.Ruled, SectionTermination.Cap, SectionTermination.Cap);

    private static Section Station(string name, double z, SectionPoint2D[] points) =>
        new(name, SectionFrame.Create(new(0,0,z), new(1,0,0), new(0,1,0)),
            new(name, points.Select((point, i) => new SectionProfileSpan($"e{i}",
                new SectionProfileCurve.Line(point, points[(i + 1) % points.Length]))).ToArray(), "e0"));

    private static void Check(BrepBody body, double expected)
    {
        var policy = SurfaceMeshPolicy.FromDisplayOptions(DisplayTessellationOptions.Default with { ChordTolerance = .002 });
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, policy, out var mesh, out var error), error);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var topology), topology.ToString());
        Assert.True(topology.IsWatertight && topology.IsOutwardOriented, topology.ToString());
        Assert.InRange(topology.SignedVolume, expected - .02, expected + .02);
    }
}
