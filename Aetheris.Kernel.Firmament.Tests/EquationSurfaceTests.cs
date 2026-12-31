using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class EquationSurfaceTests
{
    private static string Source(string name) => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/EquationSurfaces/" + name + ".firmament"));

    [Theory]
    [InlineData("blade-root")]
    [InlineData("fender")]
    public void BothRealizedRailsMatchAcrossTheExportedQuintic(string fixture)
    {
        var text = Source(fixture);
        var parsed = FirmamentV2Parser.Parse(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var laws = parsed.Document!.StaticAuthoring!.EquationSurfaces!;
        var law = Assert.Single(laws,s=>s.Blend != null);
        var patch = law.Construction.Support.BSplineSurfaceWithKnots!;
        Assert.Equal(fixture=="fender" ? 5 : 3,patch.DegreeU);
        Assert.Equal(5,patch.DegreeV);
        var review = SurfaceReview.Measure(law.Construction);
        Assert.InRange(review.PositionMm.Value,0,1e-9);
        Assert.InRange(review.CurvatureErrorPerMm.Value,0,1e-8);
        var blend = review.Blend!;
        Assert.True(blend.MinimumNormalAlignment > 0 && blend.MinimumTransverseSpeed > 0);
        foreach (var seam in new[]{blend.StartJoin,blend.EndJoin})
            Assert.Equal("G2WithinSampledTolerance",seam.Status);
        if (fixture=="blade-root")
        {
            // The land and skin have genuinely different break sets.
            var breaks = laws.Where(l=>l.Blend==null).Select(l=>l.Construction.Support.BSplineSurfaceWithKnots!.KnotValuesU).ToArray();
            Assert.NotEqual(breaks[0].Count,breaks[1].Count);
            Assert.Equal(breaks.SelectMany(b=>b).Distinct().Order(),patch.KnotValuesU);
            Assert.Contains(review.Joins,j=>j.Status=="G1");
            Assert.InRange(review.CurvatureJumpPerMm.Value,1e-6,1e-4);
        }
        else Assert.Empty(review.Joins);
        for (int i=0;i<=113;i++)
        {
            var u = i/113d;
            var v = (i*17%71)/71d;
            Assert.InRange((law.Source.Evaluate(u,v).Point-patch.Evaluate(u,v)).Length,0,1e-9);
        }
        var build = FirmamentBuildAndExport.CompileSource(text);
        Assert.True(build.IsSuccess,string.Join("; ",build.Diagnostics));
        Assert.Equal(3,build.Value.StepText.Split("=ADVANCED_FACE(").Length-1);
    }

    [Fact]
    public void LinearControlsPreserveOneSidedJetsOnUnequalKnotVectors()
    {
        var source = Source("blade-root").Replace("startSpeed: 2.5","startSpeed: [2.2, 2.8]");
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var law = parsed.Document!.StaticAuthoring!.EquationSurfaces!.Single(s=>s.Blend!=null);
        Assert.Equal(5,law.Construction.Support.BSplineSurfaceWithKnots!.DegreeU);
        Assert.Equal(2.8,law.Blend!.AtU1!.StartSpeed);
        Assert.InRange(law.Certificate.MaximumSampledPositionResidual,0,1e-9);
        Assert.InRange(law.Certificate.MaximumSampledCurvatureErrorPerMm!.Value,0,1e-8);
    }

    [Fact]
    public void BlendIsQueryableAsAConceptSurface()
    {
        var source = Source("fender");
        var gauge = source[..source.IndexOf("Panel Bonnet",StringComparison.Ordinal)] +
            "Box Gauge { size: [10mm, Body.Shoulder.At(0.5, 0.37).Y, 2mm] } }";
        var parsed = FirmamentV2Parser.Parse(gauge);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var law = parsed.Document!.StaticAuthoring!.EquationSurfaces!.Single(s=>s.Blend!=null);
        var box = Assert.IsType<FirmamentV2BoxRecord>(Assert.Single(parsed.Document.Solids).Primitive);
        Assert.Equal(law.Construction.Support.BSplineSurfaceWithKnots!.Evaluate(.5,.37).Y,box.Size[1],7);
    }

    [Fact]
    public void RootLandMatchesCirStockAndDetectsAnIncorrectSetback()
    {
        var parsed = FirmamentV2Parser.Parse(Source("blade-root"));
        var land = parsed.Document!.StaticAuthoring!.EquationSurfaces!.Single(s=>s.Name=="Airfoil.Platform");
        var stock = new Aetheris.Continuum.Backends.Sdf.SdfBoxNode(200,200,10);
        var check = SurfaceReview.MeasureField(land.Construction,stock.Evaluate);
        Assert.InRange(check.AbsoluteResidual.Value,0,1e-10);
        var wrong = stock with { Depth = 9 };
        Assert.Equal(.5,SurfaceReview.MeasureField(land.Construction,wrong.Evaluate).RootMeanSquare,9);
        Assert.Throws<InvalidOperationException>(()=>SurfaceReview.MeasureField(land.Construction,_=>double.NaN));
    }

    [Theory]
    [InlineData("Body.Hood.V1","Body.Hood.V0","ending in .V1")]
    [InlineData("Body.Flank.V0","Body.Missing.V0","ending in .V0")]
    [InlineData("startSpeed","startSpeed: 0","positive")]
    [InlineData("startSpeed","startSpeed: [12, -2]","positive")]
    [InlineData("startSpeed","startSpeed: [12, 13, 14]","dimensionless")]
    [InlineData("startSpeed","startSpeed: 3mm","dimensionless")]
    [InlineData("startSpeed","startSpeed: 200","Folded")]
    [InlineData("startSpeed","badField: 19","Unknown blend field")]
    public void BlendRefusesInvalidInputs(string from,string to,string reason)
    {
        var source = Source("fender");
        var original = source.Split('\n').Single(line=>line.TrimStart().StartsWith("startSpeed:",StringComparison.Ordinal)).Trim();
        var parsed = FirmamentV2Parser.Parse(source.Replace(from=="startSpeed" ? original : from,to));
        Assert.False(parsed.IsSuccess);
        Assert.Contains(parsed.SyntaxDiagnostics,d=>d.Message.Contains(reason,StringComparison.Ordinal));
    }

    [Fact]
    public void TypedCrownFeedsSeriesAndOrdinarySolidDimensions()
    {
        var text = Source("crown");
        var parsed = FirmamentV2Parser.Parse(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var data = parsed.Document!.StaticAuthoring!;
        var law = Assert.Single(data.EquationSurfaces!);
        Assert.Equal("Layout.Hood",law.Name);
        Assert.Equal("ExactPolynomialBSpline",law.GeometryKind);
        Assert.Equal(33.75,law.Source.Evaluate(.5,.5).Point.Z,10);
        Assert.Equal(33.75,law.Construction.Support.BSplineSurfaceWithKnots!.Evaluate(.5,.75).Z,10);
        Assert.Equal(300,Assert.Single(data.ConceptPoints!).Points[1].Coordinates[0],10);
        Assert.True(FirmamentBuildAndExport.CompileSource(text).IsSuccess);
    }

    [Fact]
    public void PanelUsesTheAuthoredTwistWithItsOwnOrientation()
    {
        var text = Source("twist").Replace("surface: Layout.Skin","surface: Layout.Skin; orientation: Back");
        var parsed = FirmamentV2Parser.Parse(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var law = Assert.Single(parsed.Document!.StaticAuthoring!.EquationSurfaces!);
        var panel = Assert.Single(parsed.Document.Panels!);
        Assert.False(panel.Orientation.SameSense);
        Assert.True(FirmamentPanelCompiler.Compile(text).IsSuccess);
        Assert.Same(law.Source,panel.SurfaceConstruction.AuthoredPatch);
        Assert.Equal(SurfaceMaterializationKind.ApproximatedNonRationalBSpline, panel.SurfaceConstruction.MaterializationKind);
        Assert.InRange(law.Certificate.InterpolationErrorBound!.Value,law.Certificate.MaximumSampledPositionResidual,.05);
        Assert.Equal(30*System.Math.Sin(.31*System.Math.PI/2),law.Source.Evaluate(1,.31).Point.Y,10);
    }

    [Fact]
    public void AtUsesEquationRatherThanItsApproximation()
    {
        var source = Source("twist").Replace("Panel Strip { surface: Layout.Skin }",
            "Box Gauge { size: [10mm, Layout.Skin.At(1, 0.31).Y, 2mm] }");
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var law = Assert.Single(parsed.Document!.StaticAuthoring!.EquationSurfaces!);
        var actual = law.Source.Evaluate(1,.31).Point.Y;
        Assert.True(System.Math.Abs(actual-law.Construction.Support.BSplineSurfaceWithKnots!.Evaluate(1,.31).Y) > 1e-10);
        var gauge = Assert.IsType<FirmamentV2BoxRecord>(Assert.Single(parsed.Document.Solids).Primitive);
        Assert.Equal(actual,gauge.Size[1],9);
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess);
        Assert.False(FirmamentV2Parser.Parse(source.Replace("At(1, 0.31)", "At(1, 1.01)")).IsSuccess);
    }

    [Fact]
    public void BladeCubicSupportTracksTheEquationOffGridAndExportsBothOrientations()
    {
        var text = Source("blade");
        var parsed = FirmamentV2Parser.Parse(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var law = Assert.Single(parsed.Document!.StaticAuthoring!.EquationSurfaces!);
        var fit = law.Construction.Support.BSplineSurfaceWithKnots!;
        Assert.Equal((3,3),(fit.DegreeU,fit.DegreeV));
        Assert.InRange(law.Certificate.InterpolationErrorBound!.Value,0,.005);
        Assert.InRange(law.Certificate.MaximumNormalDeviationDegrees!.Value,0,.05);
        for (int i=0; i<=101; i++)
        for (int j=0; j<=37; j++)
        {
            var u = i/101d;
            var v = j/37d;
            var delta = fit.Evaluate(u,v) - law.Source.Evaluate(2*u-1,v).Point;
            Assert.InRange(delta.Length,0,law.Certificate.InterpolationErrorBound.Value);
        }
        foreach (var back in new[] { false,true })
        {
            var result = FirmamentBuildAndExport.CompileSource(back ? text : text.Replace("; orientation: Back",""));
            Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
            var step = result.Value.StepText;
            Assert.Contains("B_SPLINE_SURFACE_WITH_KNOTS",step);
            Assert.EndsWith(back ? ",.F.);" : ",.T.);", Assert.Single(step.Split('\n')
                .Where(line => line.Contains("=ADVANCED_FACE("))).Trim());
            Assert.Equal(4,step.Split("=EDGE_CURVE(").Length-1);
        }
    }

    [Fact]
    public void SeparatePanelsRetainBothShellsAndAnUnmodifiedEquation()
    {
        var text = Source("twist").Replace("Panel Strip", "Panel Reverse { surface: Layout.Skin; orientation: Back } Panel Strip");
        var build = FirmamentBuildAndExport.CompileSource(text);
        Assert.True(build.IsSuccess,string.Join("; ",build.Diagnostics));
        Assert.Equal(2,build.Value.StepText.Split("=OPEN_SHELL(").Length-1);
        Assert.Equal(2,build.Value.StepText.Split("=ADVANCED_FACE(").Length-1);
    }

    [Theory]
    [InlineData("2mm*u*u","G2WithinSampledTolerance")]
    [InlineData("1mm*u*u","G1")]
    [InlineData("2mm*u","G0")]
    [InlineData("2mm","BelowG0")]
    public void EdgeReviewDistinguishesGeometricContinuityFromParameterSpeed(string z,string status)
    {
        var text = Source("joins").ReplaceLineEndings("\n").Replace("from: CrownPoint(u, v)\n        }\n    }",
            $"from: Point3(10mm*u, 10mm*v, {z})\n        }}\n    }}");
        var parse = FirmamentV2Parser.Parse(text);
        Assert.True(parse.IsSuccess,string.Join("; ",parse.Diagnostics));
        var laws = parse.Document!.StaticAuthoring!.EquationSurfaces!;
        var report = SurfaceReview.CompareEdges(laws[0].Construction.Support.BSplineSurfaceWithKnots!,"U1",
            laws[1].Construction.Support.BSplineSurfaceWithKnots!,"U0");
        Assert.Equal(status,report.Status);
        if (status == "G1") Assert.Equal(.02,report.CurvatureJumpPerMm.Value,10);
    }

    [Theory]
    [InlineData("0.001")]
    [InlineData("0.0001")]
    public void CurvatureTargetReducesReflectedRayErrorWithoutWorseningTheWorstKnot(string target)
    {
        var source = Source("blade");
        static PanelConstruction Fit(string text)
        {
            var parse = FirmamentV2Parser.Parse(text);
            Assert.True(parse.IsSuccess,string.Join("; ",parse.Diagnostics));
            return Assert.Single(parse.Document!.Panels!).SurfaceConstruction;
        }
        var original = SurfaceReview.Measure(Fit(source));
        var refined = Fit(source.Replace("0.005mm",$"0.005mm; maxCurvatureErrorPerMm: {target}"));
        var result = SurfaceReview.Measure(refined);
        var budget = double.Parse(target,System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(result.CurvatureErrorPerMm.Value,0,budget);
        Assert.InRange(result.CurvatureJumpPerMm.Value,0,Math.Min(original.CurvatureJumpPerMm.Value,budget));
        Assert.True(result.ReflectionDegrees.Value < original.ReflectionDegrees.Value/2);
        Assert.Contains(result.Joins,j => j.Status == "G1");
        Assert.All(result.Joins,j => Assert.True(j.GapMm.Value < 1e-9 && j.NormalDegrees.Value < 1e-8));
        Assert.Equal(result.CurvatureErrorPerMm.Value,refined.Approximation!.MaximumSampledCurvatureErrorPerMm);
        Assert.InRange(result.PositionMm.Value,0,.005);
    }

    [Theory]
    [InlineData("0mm")]
    [InlineData("-1")]
    [InlineData("0.000000000001")]
    public void BadOrUnachievableCurvatureRequestsDoNotSilentlyFallBack(string target)
    {
        var text = Source("blade").Replace("0.005mm",$"0.005mm; maxCurvatureErrorPerMm: {target}");
        var parse = FirmamentV2Parser.Parse(text);
        Assert.False(parse.IsSuccess);
        Assert.Contains(parse.SyntaxDiagnostics,d=>d.Message.Contains("maxCurvatureErrorPerMm"));
    }

    [Theory]
    [InlineData("parameters: [s, t]", "parameters: [s, s]")]
    [InlineData("domainV: [-1, 1]", "domainV: [1, 1]")]
    [InlineData("domainU: [0, 1]", "domainU: [0, 1mm]")]
    [InlineData("span: 600mm", "span: 600mm tol 0.1mm")]
    [InlineData("Crown(s, t, Design)", "Point3(s, t, 0mm)")]
    [InlineData("Crown(s, t, Design)", "Point3(1mm*s, 1mm*t, 1mm*Sin(s))")]
    [InlineData("Crown(s, t, Design)", "Point3(1mm*s, 0mm, 0mm)")]
    [InlineData("representation: Exact", "representation: Exact; maxDeviation: 0.1mm")]
    [InlineData("representation: Exact", "representation: Approximate")]
    [InlineData("Crown(s, t, Design)", "Point3(s*1mm, s*t*1mm, 0mm)")]
    [InlineData("At(0.5, 0.5)", "At(0.5, 0.5mm)")]
    public void RefusesMalformedOrUnqualifiedLaws(string before, string after)
    {
        var text = Source("crown");
        Assert.Contains(before,text);
        Assert.False(FirmamentV2Parser.Parse(text.Replace(before,after)).IsSuccess);
    }
}
