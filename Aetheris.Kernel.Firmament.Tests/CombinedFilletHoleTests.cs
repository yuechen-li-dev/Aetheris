using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class CombinedFilletHoleTests
{
    [Theory]
    [InlineData("Regression/FrontendX4/cases/d05-fillet-with-hole.firmament", 11, 5, 4d, 0d)]
    [InlineData("Regression/Fillet/top-boundary-with-counterbore.firmament", 14, 7, 3d, 2d)]
    public void AuthoredFilletAndHoles_AdmitTogetherAndSurviveStep(string file, int faces, int cylinders, double shaftA, double shaftB)
    {
        var source = Source(file);
        var result = AdmitAndBuild(source, true);
        // The Box's top-rim fillet is the Compose rim finish, built with the holes in one plan.
        Assert.Equal("ProfileRimCavityRetention", result.ExportedFeatureKind);
        Assert.Equal("Body", result.ExportedFeatureId);
        var correspondence = Assert.IsType<SemanticTopologyCorrespondence>(result.RuntimeCorrespondence);
        var body = Assert.IsType<BrepBody>(result.RuntimeBody);
        var rounds = correspondence.Descendants.Where(d => d.Role == SemanticTopologyRole.FilletSurface).ToArray();
        Assert.Equal(4, rounds.Length);
        Assert.All(rounds, round => Assert.Equal(SurfaceGeometryKind.Cylinder, body.GetFaceSurface(round.Face!.Value).Kind));
        var shaftRadii = new List<double>();
        foreach (var wall in correspondence.Descendants.Where(d => !d.IsTopologyAlias && d.Role is SemanticTopologyRole.HoleWallFace
                     or SemanticTopologyRole.HoleCounterboreShaftWallFace or SemanticTopologyRole.HoleCounterboreWallFace))
        {
            var radius = body.GetFaceSurface(wall.Face!.Value).Cylinder!.Value.Radius;
            if (wall.Role == SemanticTopologyRole.HoleCounterboreWallFace) Assert.Equal(4d, radius, 9);
            else shaftRadii.Add(radius);
        }
        Assert.Equal((shaftB > 0 ? new[] { shaftA, shaftB } : new[] { shaftA }).Order(), shaftRadii.Order());
        var expectedHost = 24000 - 200 * (1 - Math.PI / 4) + 4 * (5d / 3 - Math.PI / 2);
        var expectedRemoved = Math.PI * (shaftA * shaftA + shaftB * shaftB) * 10;
        if (shaftB > 0) expectedRemoved += Math.PI * (16 - shaftB * shaftB) * 3;
        var mass = BrepMassProperties.Evaluate(body, new(.01, Math.PI / 90, .01, MinimumSegments: 64, MaximumSegments: 256));
        Assert.InRange(mass.AbsoluteVolume, (expectedHost - expectedRemoved) * .9999, (expectedHost - expectedRemoved) * 1.0001);
        var imported = Step242Importer.ImportBody(result.StepText);
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Equal(faces, imported.Value.Topology.Faces.Count());
        Assert.Equal(cylinders, imported.Value.Geometry.Surfaces.Count(s => s.Value.Kind == SurfaceGeometryKind.Cylinder));
        Assert.Equal(4, imported.Value.Geometry.Curves.Count(c => c.Value.Kind == CurveGeometryKind.Ellipse3));
        Assert.True(BrepMassProperties.Evaluate(imported.Value).IsEnclosed);
        Assert.True(BrepExportPreflight.Validate(imported.Value).IsValid);
        var repeated = FirmamentBuildAndExport.CompileSource(source);
        Assert.Equal(result.StepText, repeated.Value.StepText);
    }

    [Theory]
    [InlineData("Center: Point2(0mm, 0mm)", "Center: Point2(24mm, 0mm)", "Radius: 1mm", "Radius: 1mm", true, 0)]
    [InlineData("Center: Point2(0mm, 0mm)", "Center: Point2(24mm, 0mm)", "Radius: 1mm", "Radius: 2mm", false, 5)] // at the hole the rim reaches
    [InlineData("Center: Point2(0mm, 0mm)", "Center: Point2(25mm, 0mm)", "Radius: 1mm", "Radius: 2mm", false, 5)]
    [InlineData("Center: Point2(0mm, 0mm)", "Center: Point2(0mm, 0mm)", "Radius: 1mm", "Radius: 10mm", false, 6)] // at the finish
    public void InteractionAndRadiusBoundaries_AgreeBetweenValidateAndBuild(string oldCenter, string center, string oldRadius, string radius, bool accepted, int line)
    {
        var source = Source("Regression/FrontendX4/cases/d05-fillet-with-hole.firmament").Replace(oldCenter, center).Replace(oldRadius, radius);
        AdmitAndBuild(source, accepted);
        if (accepted) return;
        var build = FirmamentBuildAndExport.CompileSource(source);
        var presented = build.Diagnostics.Select(d => FirmamentBuildAdmissionValidation.Present(d, "test.firmament", source)).ToArray();
        // Located, with an explanation beyond its code.
        Assert.Contains(presented, d => d.Line == line && d.Message.Length > d.Code.Length);
    }

    [Fact]
    public void RemovingTheHole_PreservesTheExactFilletSurfaceFamilyAndStockFrame()
    {
        var source = Source("Regression/FrontendX4/cases/d05-fillet-with-hole.firmament");
        var withoutHole = string.Join('\n', source.Split('\n').Where(line => !line.Contains("Hole<Shaft>")));
        var result = AdmitAndBuild(withoutHole, true);
        Assert.Equal("TopBoundaryFillet", result.ExportedFeatureKind);
        var body = result.RuntimeBody!;
        Assert.Equal(10, body.Topology.Faces.Count());
        Assert.Equal(4, body.Geometry.Surfaces.Count(s => s.Value.Kind == SurfaceGeometryKind.Cylinder));
        Assert.Equal(0, body.Topology.Vertices.Select(v => { Assert.True(body.TryGetVertexPoint(v.Id, out var p)); return p.Z; }).Min(), 9);
        Assert.Equal(10, body.Topology.Vertices.Select(v => { Assert.True(body.TryGetVertexPoint(v.Id, out var p)); return p.Z; }).Max(), 9);
    }

    [Fact]
    public void FilletAndHoles_PreserveExplicitAp242Pmi()
    {
        var source = Source("Canonical/PMI/multiple-hole-dimensions-with-chamfer.firmament")
            .Replace("Kind: Chamfer Distance: 1mm", "Kind: Fillet Radius: 1mm");
        var result = AdmitAndBuild(source, true);
        var pmi = Step242SemanticPmiInspector.Inspect(result.StepText);
        Assert.True(pmi.Success, string.Join("; ", pmi.Diagnostics));
        Assert.Equal(1, pmi.DatumCount);
        Assert.Equal(2, pmi.DimensionCount);
        Assert.Equal(2, result.DimensionInspection!.Count);
    }

    [Theory]
    [InlineData("shaft-tangent", "CombinedFeaturePlanChainInvalid", 5)]
    [InlineData("side-rim-intersects-hole", "CombinedFeatureInteractionUnsupported", 6)]
    [InlineData("overlapping-holes", "ComposeShaftIntersectsExistingCavity", 6)] // at the hole that overlaps
    public void UnadmittedCombinations_KeepActionableLocatedDiagnostics(string variant, string code, int line)
    {
        var source = Source("Regression/FrontendX4/cases/d05-fillet-with-hole.firmament");
        source = variant switch
        {
            "shaft-tangent" => source.Replace("Point2(0mm, 0mm)", "Point2(26mm, 0mm)"),
            "side-rim-intersects-hole" => source.Replace("Face: +Z", "Face: +X").Replace("Point2(0mm, 0mm)", "Point2(25.5mm, 0mm)"),
            _ => source.Replace("    EdgeFinish", "    Hole<Shaft> Other { on: +Z; center: [1mm,0mm]; diameter: 4mm; end: ThroughAll }\n    EdgeFinish")
        };
        AdmitAndBuild(source, false);
        var build = FirmamentBuildAndExport.CompileSource(source);
        var diagnostics = build.Diagnostics.Select(d => FirmamentBuildAdmissionValidation.Present(d, "test.firmament", source)).ToArray();
        Assert.Contains(diagnostics, d => d.Code == code && d.Line == line && d.SourceSpan is not null);
    }

    [Theory]
    [InlineData("+Z", 0, 0, 1)]
    [InlineData("-Z", 0, 0, -1)]
    [InlineData("+X", 1, 0, 0)]
    [InlineData("-X", -1, 0, 0)]
    [InlineData("+Y", 0, 1, 0)]
    [InlineData("-Y", 0, -1, 0)]
    public void PrincipalBoxRims_AreExactAndRetainMixedThroughHoles(string axis, int x, int y, int z)
    {
        var source = MixedHoles().Replace("face: +Z; target: Boundary", $"face: {axis}; target: Boundary");
        var product = AdmitAndBuild(source, true);
        var result = Step242Importer.ImportBody(product.StepText);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var body = result.Value;
        Assert.True(BrepExportPreflight.Validate(body).IsValid);
        Assert.True(BrepMassProperties.Evaluate(body).IsEnclosed);
        Assert.Equal(16, body.Topology.Faces.Count());
        AssertFinishedSide(body, axis);
        var normal = new Vector3D(x, y, z);
        var cylinders = body.Geometry.Surfaces.Select(s => s.Value.Cylinder).OfType<Aetheris.Kernel.Core.Geometry.Surfaces.CylinderSurface>().ToArray();
        Assert.Equal(4, cylinders.Count(c => Math.Abs(c.Radius - 1) < 1e-8 && Math.Abs(c.Axis.ToVector().Dot(normal)) < 1e-8));
        Assert.Equal(4, cylinders.Count(c => c.Radius >= 2 && Math.Abs(c.Axis.Z) > .999999));
        Assert.Single(body.Geometry.Surfaces, s => s.Value.Kind == SurfaceGeometryKind.Cone);
        Assert.Equal(4, body.Geometry.Curves.Count(c => c.Value.Kind == CurveGeometryKind.Ellipse3));
        // A counterbore's entry is its mouth.
        Assert.Equal(3, product.RuntimeCorrespondence!.Descendants.Count(d => d.Role is SemanticTopologyRole.HoleEntryLoop or SemanticTopologyRole.HoleCounterboreMouthLoop));
        Assert.Equal(3, product.RuntimeCorrespondence.Descendants.Count(d => d.Role == SemanticTopologyRole.HoleExitLoop));
    }

    [Theory]
    [InlineData("[0mm, -10mm]", true)]
    [InlineData("[-8mm, 0mm]", false)]
    [InlineData("[-4.995mm, 0mm]", false)] // a 0.005 mm ligament between the two entries
    public void PlainAndRecessedBoxHoles_UseTheirLargerEntryDiametersForClearance(string center, bool accepted)
    {
        var source = MixedHoles().Replace("[0mm, -10mm]", center)
            .Replace("    EdgeFinish<Fillet> TopEdge { face: +Z; target: Boundary; radius: 1mm }\n", "");
        var product = AdmitAndBuild(source, accepted);
        if (!accepted) return;
        Assert.Equal("line-arc-profile-composition", product.ExportedFeatureKind); // a Box with holes is built as a Compose
        Assert.Equal(12, product.RuntimeBody!.Topology.Faces.Count());
        Assert.Contains(product.RuntimeCorrespondence!.Descendants, d => d.Role == SemanticTopologyRole.HoleCountersinkWallFace);
        Assert.Contains(product.RuntimeCorrespondence.Descendants, d => d.Role == SemanticTopologyRole.HoleCounterboreShoulderFace);
    }

    [Theory]
    [InlineData("+Z")]
    [InlineData("-Z")]
    [InlineData("+X")]
    [InlineData("-X")]
    [InlineData("+Y")]
    [InlineData("-Y")]
    public void ChamferLeavesTheRecessesOnTopAndTheDiameterOnTheShaft(string axis)
    {
        var source = MixedHoles()
            .Replace("EdgeFinish<Fillet>", "EdgeFinish<Chamfer>")
            .Replace("face: +Z; target: Boundary; radius:", $"face: {axis}; target: Boundary; distance:");
        source = source.Insert(source.LastIndexOf('}'), "  Pmi { HoleDiameter Size { target: Fastener value: 4mm } }\n");
        var product = AdmitAndBuild(source, true);
        var body = Step242Importer.ImportBody(product.StepText).Value;
        AssertFinishedSide(body, axis);
        Assert.True(BrepExportPreflight.Validate(body).IsValid);
        if (axis != "+Z")
        {
            Assert.Equal(["BoxFaceBoundaryFinish", "PlanarFaceThroughHole"], product.Combined!.OrderedStages);
            Assert.Equal(4, product.Combined.EdgeFinishDescendantCount);
        }

        var holes = FirmamentHoleMeasurement.MeasureAll(product).ToDictionary(h => h.Name);
        Assert.Equal(3, holes.Count);
        var bore = holes["Fastener"];
        Assert.Equal([12d, 0, 10], bore.EntryMm);
        Assert.Equal([12d, 0, 0], bore.ExitMm);
        Assert.Equal(3, bore.CounterboreDepthMm!.Value, 8);
        Assert.Equal(8, bore.CounterboreDiameterMm!.Value, 8);
        Assert.Equal([0d, -10, 10], holes["Flush"].EntryMm);
        Assert.Equal(1, holes["Flush"].CountersinkDepthMm!.Value, 8);
        var diameter = Assert.Single(Step242SemanticPmiInspector.Inspect(product.StepText).Items, i => i.Kind == "Diameter");
        Assert.Equal(4, diameter.Value);
        var entity = Assert.Single(diameter.GeometricFaceEntityIds);
        var shaft = Assert.Single(body.Bindings.FaceBindings, binding => binding.SourceStepEntityId == entity);
        Assert.Equal(2d, body.GetFaceSurface(shaft.FaceId).Cylinder!.Value.Radius, 9);
    }

    [Theory]
    [InlineData("24.99", true)]
    [InlineData("24.995", false)]
    public void SideRimChecksClearanceAtTheCounterboreMouth(string x, bool accepted)
    {
        // The +X round leaves the top plane at X=29. The recess radius is 4, the shaft radius only 2.
        var source = MixedHoles().Replace("face: +Z", "face: +X")
            .Replace("[12mm, 0mm]", $"[{x}mm, 0mm]");
        AdmitAndBuild(source, accepted);
        if (!accepted)
            Assert.Contains(FirmamentBuildAndExport.CompileSource(source).Diagnostics,
                d => d.SourceSpan is not null && d.Message.Contains("Fastener") && d.Message.Contains("0.01mm"));
    }

    // Axis alignment alone cannot distinguish a finish from its mirror. Only the four
    // original corners on the opposite plane survive a complete rim cut.
    private static void AssertFinishedSide(BrepBody body, string face)
    {
        foreach (var x in new[] { -30, 30 })
        foreach (var y in new[] { -20, 20 })
        foreach (var z in new[] { 0, 10 })
        {
            var coordinate = face[1] switch { 'X' => x, 'Y' => y, _ => z - 5 };
            var selected = (face[0] == '+') == (coordinate > 0);
            var present = body.Topology.Vertices.Any(v => body.TryGetVertexPoint(v.Id, out var p)
                && Math.Abs(p.X - x) < 1e-8 && Math.Abs(p.Y - y) < 1e-8 && Math.Abs(p.Z - z) < 1e-8);
            Assert.Equal(!selected, present);
        }
    }

    private static string MixedHoles() => Source("Regression/Fillet/top-boundary-with-counterbore.firmament").Replace("\r\n", "\n")
        .Replace("    EdgeFinish<Fillet>", """
              Hole<Countersink> Flush {
                on: +Z; center: [0mm, -10mm]; diameter: 6mm; end: ThroughAll
                countersinkDiameter: 8mm; countersinkAngle: 90deg
              }
          """ + "\n    EdgeFinish<Fillet>");

    [Fact]
    public void CounterboreEntryRadius_DeterminesFinishClearance()
    {
        var source = Source("Regression/Fillet/top-boundary-with-counterbore.firmament")
            .Replace("[12mm, 0mm]", "[25mm, 0mm]");
        AdmitAndBuild(source, false);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.Contains(result.Diagnostics, d => d.Message.StartsWith("ProfileRimFinishCavityInterference:Fastener:", StringComparison.Ordinal));
    }

    private static FirmamentStepExportResult AdmitAndBuild(string source, bool accepted)
    {
        var report = FirmamentBuildAdmissionValidation.Admit(FirmamentV2ValidationReportBuilder.Build(FirmamentV2Parser.Parse(source)), source);
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(accepted == build.IsSuccess, string.Join("; ", build.Diagnostics.Select(d => d.Message)));
        Assert.Equal(accepted ? "valid" : "invalid", report.Status);
        return accepted ? build.Value : null!;
    }

    private static string Source(string file) => FirmamentCorpusHarness.ReadFixtureText("fixtures/" + file);
}
