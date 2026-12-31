using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class EquationSurfaceTests
{
    private static string Source(string name) => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/EquationSurfaces/" + name + ".firmament"));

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
