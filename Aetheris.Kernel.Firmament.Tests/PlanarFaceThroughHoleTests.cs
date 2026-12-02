using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class PlanarFaceThroughHoleTests
{
    [Theory]
    [InlineData(1.5)]
    [InlineData(2.5)]
    public void DraftedHollowWallHoleRetainsTheStockOrigin(double draft)
    {
        var fixture = FirmamentCorpusHarness.ReadFixtureText("fixtures/Canonical/Mold/drafted-hollow-cover.firmament");
        var source = fixture[..fixture.IndexOf("\nMold ", StringComparison.Ordinal)]
            .Replace("draft: 1.5deg", FormattableString.Invariant($"draft: {draft}deg"), StringComparison.Ordinal);
        var original = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(original.IsSuccess, string.Join("\n", original.Diagnostics.Select(d => d.Message)));
        var entry = original.Value.RuntimeCorrespondence!.Descendants.Where(d => d.Face.HasValue && d.FirmamentSelector is not null
                && d.SourceStableId.StartsWith("profile:bodyCavity0.", StringComparison.Ordinal))
            .Select(d => (Face: d, Frame: PlanarFaceThroughHole.Support(original.Value.RuntimeBody!, d.Face!.Value, d.SupportOrigin)))
            .First(d => d.Frame is not null);
        var u = entry.Frame!.Boundary.Average(p => p[0]);
        var v = entry.Frame.Boundary.Average(p => p[1]);
        var hole = FormattableString.Invariant($"    Hole<Shaft> vent {{ on: {entry.Face.FirmamentSelector}; center: Point2({u:R}mm, {v:R}mm); diameter: 4mm; end: ThroughAll }}\n");
        var cut = FirmamentBuildAndExport.CompileSource(source.Replace("    Base stock", hole + "    Base stock", StringComparison.Ordinal));
        Assert.True(cut.IsSuccess, string.Join("\n", cut.Diagnostics.Select(d => d.Message)));
        var origins = cut.Value.RuntimeComposeFaceOrigins!;
        Assert.Single(origins, pair => pair.Value.Operation == "vent" && pair.Value.Role == ComposeFaceRole.HoleWall);
        Assert.Single(origins, pair => pair.Value.Operation == "stock" && pair.Value.Role == ComposeFaceRole.Side
            && pair.Value.TrimmedBy?.Contains("vent", StringComparer.Ordinal) == true);
        Assert.Single(origins, pair => pair.Value.Operation == "bodyCavity0" && pair.Value.Role == ComposeFaceRole.Side
            && pair.Value.TrimmedBy?.Contains("vent", StringComparer.Ordinal) == true);
        Assert.True(Step242Importer.ImportBody(cut.Value.StepText).IsSuccess);
    }

    [Theory]
    [InlineData(16d, -10d, 6d, true)]
    [InlineData(6d, -10d, 6d, false)] // Tangent to the upright: no zero-width wall.
    [InlineData(16d, -2d, 6d, false)]
    public void BracketFoot_PreservesSourceFrameAndBuildsExactThroughCavity(double x, double y, double diameter, bool admitted)
    {
        var fixture = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/OrientedComposeHoles/simple-bracket-through-hole.firmament");
        var original = fixture[..fixture.IndexOf("  Modify", StringComparison.Ordinal)] + "}";
        var baseline = FirmamentBuildAndExport.CompileSource(original);
        Assert.True(baseline.IsSuccess, string.Join(";", baseline.Diagnostics.Select(d => d.Message)));
        var host = baseline.Value.RuntimeBody!;
        _ = new GeometrySourceMap(baseline.Value.RuntimeCorrespondence!);
        var target = baseline.Value.RuntimeCorrespondence!.Descendants.Where(d => d.Face is not null && d.FirmamentSelector is not null)
            .Select(d => (Descendant: d, Frame: PlanarFaceThroughHole.Support(host, d.Face!.Value)))
            .Single(d => d.Frame is not null && d.Frame.Normal[2] > .99 && Math.Abs(d.Frame.Origin[2] - 3d) < 1e-8);
        var frame = target.Frame!; var p = new Point3D(x, y, 3d); var relative = p - new Point3D(frame.Origin[0], frame.Origin[1], frame.Origin[2]);
        var u = relative.Dot(new(frame.X[0], frame.X[1], frame.X[2])); var v = relative.Dot(new(frame.Y[0], frame.Y[1], frame.Y[2]));
        var source = original[..original.LastIndexOf('}')] + FormattableString.Invariant($"Modify bracket {{ Hole<Shaft> Mount {{ On: {target.Descendant.FirmamentSelector}; Center: Point2({u}mm, {v}mm); Diameter: {diameter}mm; End: ThroughAll }} }} }}");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.Equal(admitted, built.IsSuccess);
        if (!admitted) { Assert.Contains(built.Diagnostics, d => d.Message.Contains("clearance", StringComparison.Ordinal)); return; }
        var cylinder = built.Value.RuntimeBody!.Geometry.Surfaces.Single(s => s.Value.Cylinder is not null).Value.Cylinder!.Value;
        Assert.InRange((cylinder.Origin - p).Length, 0d, 1e-8d);
        foreach (var body in new[] { built.Value.RuntimeBody!, Step242Importer.ImportBody(built.Value.StepText).Value })
        {
            var mass = BrepMassProperties.Evaluate(body);
            Assert.True(mass.IsEnclosed); Assert.True(mass.IsOrientationConsistent);
            Assert.InRange(Math.Abs(mass.AbsoluteVolume - (4020d - Math.PI * 9d * 3d)), 0, Math.Max(mass.ErrorBound ?? 0, 1e-6));
        }
        Assert.Contains(built.Value.RuntimeCorrespondence!.Descendants, d => d.Role == SemanticTopologyRole.HoleWallFace);
    }
}
