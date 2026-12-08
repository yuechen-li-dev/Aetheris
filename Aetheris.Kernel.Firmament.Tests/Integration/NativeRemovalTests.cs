using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

[Trait("Suite", "Profile")]
public sealed class NativeRemovalTests
{
    [Theory]
    [InlineData("hole-deleted", 7, 1)]
    [InlineData("boss-deleted", 11, 5)]
    [InlineData("block-edge-round-deleted", 7, 1)]
    [InlineData("l-block-inside-round-deleted", 9, 1)]
    [InlineData("l-block-step-deleted", 8, 2)]
    [InlineData("open-slot-deleted", 10, 4)]
    [InlineData("side-notch-deleted", 9, 3)]
    [InlineData("block-bevel-deleted", 7, 1)]
    [InlineData("block-two-rounds-deleted", 8, 2)]
    [InlineData("cylinder-both-rims-rounds-deleted", 5, 2)]
    [InlineData("cylinder-rim-bevel-deleted", 4, 1)]
    [InlineData("cylinder-rim-round-deleted", 4, 1)]
    [InlineData("frustum-rim-bevel-deleted", 4, 1)]
    [InlineData("frustum-rim-round-deleted", 4, 1)]
    [InlineData("half-torus-both-rims-rounds-deleted", 4, 2)]
    [InlineData("half-torus-outer-rim-round-deleted", 3, 1)]
    [InlineData("hemisphere-rim-round-deleted", 3, 1)]
    [InlineData("hole-both-rim-rounds-deleted", 9, 2)]
    [InlineData("hole-rim-round-deleted", 8, 1)]
    [InlineData("rounded-box-top-rim-chain-deleted", 18, 8)]
    [InlineData("rounded-frustum-rounds-deleted", 5, 2)]
    [InlineData("rounded-frustum-top-round-deleted", 5, 1)]
    [InlineData("shaft-flat-deleted", 7, 1)]
    [InlineData("shaft-two-flats-deleted", 8, 2)]
    [InlineData("shaft-open-keyway-deleted", 12, 6)]
    [InlineData("hub-keyway-deleted", 13, 3)]
    [InlineData("tube-bore-ring-groove-deleted", 20, 10)]
    [InlineData("shaft-ring-groove-deleted", 7, 4)]
    [InlineData("shaft-round-groove-deleted", 5, 2)]
    [InlineData("shaft-v-groove-deleted", 6, 3)]
    [InlineData("frustum-ring-groove-deleted", 7, 4)]
    [InlineData("ball-on-plate-root-round-deleted", 5, 1)]
    [InlineData("blind-bore-floor-round-deleted", 13, 2)]
    [InlineData("box-every-round-deleted", 26, 20)]
    [InlineData("cube-corner-rounds-deleted", 10, 4)]
    [InlineData("domed-post-round-deleted", 4, 1)]
    [InlineData("double-frustum-ridge-round-deleted", 5, 1)]
    [InlineData("flat-cone-foot-round-deleted", 3, 1)]
    [InlineData("turned-post-round-deleted", 5, 1)]
    [InlineData("ball-flat-deleted", 2, 1)]
    [InlineData("frustum-flat-deleted", 6, 3)]
    [InlineData("ball-on-plate-root-bevel-deleted", 5, 1)]
    public void SuppressesAuthoredFeatureBeforeMaterialization(string fixture, int beforeFaces, int removedFaces)
    {
        var source = Read(fixture);
        var before = FirmamentBuildAndExport.CompileForMeasurement(source[..source.IndexOf("  Remove<", StringComparison.Ordinal)] + "}");
        Assert.True(before.IsSuccess, string.Join("\n", before.Diagnostics));
        var starting = Assert.IsType<BrepBody>(before.Value.RuntimeBody);
        Assert.Equal(beforeFaces, starting.Topology.Faces.Count());

        var edited = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(edited.IsSuccess, string.Join("\n", edited.Diagnostics));
        var report = Assert.IsType<FirmamentNativeRemovalReport>(edited.Value.NativeRemoval);
        Assert.Equal("BeforeMaterialization", report.Phase);
        Assert.Empty(report.RetiredFaces);
        Assert.DoesNotContain(edited.Value.MaterializedFeatures, feature => report.Targets.Contains(feature.Name));
        if (fixture == "shaft-two-flats-deleted") Assert.Equal(["LeftFlat", "RightFlat"], report.Targets);
        var body = Assert.IsType<BrepBody>(edited.Value.RuntimeBody);
        Assert.Equal(beforeFaces - removedFaces, body.Topology.Faces.Count());
        if (fixture == "block-edge-round-deleted")
        {
            var vertices = body.Topology.Vertices.Select(vertex =>
            {
                Assert.True(body.TryGetVertexPoint(vertex.Id, out var point));
                return point;
            }).ToArray();
            Assert.Contains(vertices, point => point.X == 20 && point.Y == 0 && point.Z == 10);
            Assert.Contains(vertices, point => point.X == 20 && point.Y == 10 && point.Z == 10);
        }
        var imported = Step242Importer.ImportBody(edited.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(report.RetainedFaces, imported.Value.Topology.Faces.Count());
        if (fixture == "flat-cone-foot-round-deleted")
        {
            Assert.Contains(starting.Topology.Vertices, vertex => starting.TryGetVertexPoint(vertex.Id, out var point)
                && point.X == 0d && point.Y == 0d && point.Z == 3.5d);
            Assert.Contains(imported.Value.Topology.Vertices, vertex => imported.Value.TryGetVertexPoint(vertex.Id, out var point)
                && point.X == 0d && point.Y == 0d && point.Z == 3.5d);
        }
    }

    [Fact]
    public void FrustumSideFlatRoundTripsItsHyperbolicRim()
    {
        var source = Read("frustum-flat-deleted");
        var before = FirmamentBuildAndExport.CompileSource(source[..source.IndexOf("  Remove<", StringComparison.Ordinal)] + "}");
        Assert.True(before.IsSuccess, string.Join("\n", before.Diagnostics));
        var clipped = Step242Importer.ImportBody(before.Value.StepText);
        Assert.True(clipped.IsSuccess, string.Join("\n", clipped.Diagnostics));
        var rim = Assert.Single(clipped.Value.Topology.Edges, edge =>
            clipped.Value.TryGetEdgeCurveGeometry(edge.Id, out var curve) && curve?.Hyperbola3 is not null);
        Assert.True(clipped.Value.TryGetEdgeCurveGeometry(rim.Id, out var geometry));
        var crossing = geometry!.Hyperbola3!.Value.Evaluate(0d);
        Assert.Equal(-4d, crossing.Y, 9);
        Assert.Equal(40d / 3d, crossing.Z, 9);
    }

    [Theory]
    [InlineData("domed-post-cap-turned-rounds-deleted", 1.5, 4, 6)]
    [InlineData("double-frustum-turned-rounds-deleted", 2.0, 5, 4)]
    [InlineData("turned-post-cone-turned-rounds-deleted", 1.0, 5, 6)]
    public void TurnedJunctionKeepsBothClockedSeamsInStep(string fixture, double angle, double radius, double station)
    {
        var source = Read(fixture);
        var starting = FirmamentBuildAndExport.CompileSource(source[..source.IndexOf("  Remove<", StringComparison.Ordinal)] + "}");
        Assert.True(starting.IsSuccess, string.Join("\n", starting.Diagnostics));
        var rounded = Step242Importer.ImportBody(starting.Value.StepText);
        Assert.True(rounded.IsSuccess, string.Join("\n", rounded.Diagnostics));
        var torusFaces = rounded.Value.Topology.Faces.Where(face => rounded.Value.GetFaceSurface(face.Id).Torus is not null).ToArray();
        Assert.Equal(2, torusFaces.Length);
        Assert.All(torusFaces, face => Assert.Equal(1d, rounded.Value.GetFaceSurface(face.Id).Torus!.Value.MinorRadius, 9));
        var sharedRails = Edges(rounded.Value, torusFaces[0]).Intersect(Edges(rounded.Value, torusFaces[1])).ToArray();
        Assert.Equal(2, sharedRails.Length);
        CheckPhases(rounded.Value, sharedRails.Select(edge => rounded.Value.Topology.GetEdge(edge).StartVertexId), angle);
        foreach (var torus in torusFaces)
            Assert.Equal(4, Edges(rounded.Value, torus).Count());

        var edited = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(edited.IsSuccess, string.Join("\n", edited.Diagnostics));
        Assert.Equal("BeforeMaterialization", edited.Value.NativeRemoval?.Phase);
        var restored = Step242Importer.ImportBody(edited.Value.StepText);
        Assert.True(restored.IsSuccess, string.Join("\n", restored.Diagnostics));
        var body = restored.Value;
        Assert.DoesNotContain(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Torus is not null);
        var sides = body.Topology.Faces.Where(face => body.GetFaceSurface(face.Id).Plane is null).ToArray();
        Assert.Equal(2, sides.Length);
        var rim = Edges(body, sides[0]).Intersect(Edges(body, sides[1])).Select(body.Topology.GetEdge).ToArray();
        Assert.Equal(2, rim.Length);
        Assert.All(rim, edge =>
        {
            Assert.True(body.TryGetEdgeCurveGeometry(edge.Id, out var curve));
            Assert.Equal(radius, curve!.Circle3!.Value.Radius, 9);
            Assert.Equal(station, curve.Circle3.Value.Center.Z, 9);
        });
        CheckPhases(body, rim.SelectMany(edge => new[] { edge.StartVertexId, edge.EndVertexId }).Distinct(), angle);

        var references = sides.Select(face => body.GetFaceSurface(face.Id)).Select(surface =>
            surface.Cone?.ReferenceAxis ?? surface.Cylinder?.XAxis ?? surface.Sphere!.Value.XAxis).ToArray();
        Assert.Contains(references, direction => double.Abs(direction.X - double.Cos(angle)) < 1e-9
            && double.Abs(direction.Y - double.Sin(angle)) < 1e-9);

        static IEnumerable<EdgeId> Edges(BrepBody body, Face face) =>
            face.LoopIds.SelectMany(body.GetCoedgeIds).Select(id => body.Topology.GetCoedge(id).EdgeId).Distinct();

        static void CheckPhases(BrepBody body, IEnumerable<VertexId> vertices, double angle)
        {
            var phases = vertices.Select(id =>
            {
                Assert.True(body.TryGetVertexPoint(id, out var point));
                return double.Atan2(point.Y, point.X);
            }).Order().ToArray();
            Assert.Equal(2, phases.Length);
            Assert.Equal(0d, phases[0], 9);
            Assert.Equal(angle, phases[1], 9);
        }
    }

    [Fact]
    public void SuppressingAStockJunctionFilletRestoresSharpSupports()
    {
        var source = Read("boss-root-round-deleted");
        var before = FirmamentBuildAndExport.CompileForMeasurement(source[..source.IndexOf("  Remove<", StringComparison.Ordinal)] + "}");
        Assert.True(before.IsSuccess, string.Join("\n", before.Diagnostics));
        var rounded = Assert.IsType<BrepBody>(before.Value.RuntimeBody);
        Assert.Contains(rounded.Topology.Faces, face => rounded.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Torus);

        var edited = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(edited.IsSuccess, string.Join("\n", edited.Diagnostics));
        Assert.Equal("BeforeMaterialization", edited.Value.NativeRemoval?.Phase);
        var imported = Step242Importer.ImportBody(edited.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        Assert.DoesNotContain(imported.Value.Topology.Faces, face => imported.Value.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Torus);
    }

    [Theory]
    [InlineData("box-every-round-deleted", 12)]
    [InlineData("cube-corner-rounds-deleted", 10)]
    public void RoundedBoxAndSuppressedBoxShareTheStockDatum(string fixture, double height)
    {
        var source = Read(fixture);
        foreach (var model in new[] { source[..source.IndexOf("  Remove<", StringComparison.Ordinal)] + "}", source })
        {
            var exported = FirmamentBuildAndExport.CompileSource(model);
            Assert.True(exported.IsSuccess, string.Join("\n", exported.Diagnostics));
            var body = Step242Importer.ImportBody(exported.Value.StepText);
            Assert.True(body.IsSuccess, string.Join("\n", body.Diagnostics));
            var heights = body.Value.Topology.Vertices.Select(vertex =>
            {
                Assert.True(body.Value.TryGetVertexPoint(vertex.Id, out var point));
                return point.Z;
            }).ToArray();
            Assert.Equal(0d, heights.Min(), 9);
            Assert.Equal(height, heights.Max(), 9);
        }
    }

    [Fact]
    public void BoreFloorDraftAndSharpFloorUseTheSameWallAndDepth()
    {
        var before = ReadConfiguration("blind-bore-floor-bevel-deleted", original: true);
        var after = ReadConfiguration("blind-bore-floor-bevel-deleted", original: false);
        Assert.Contains(before.Topology.Faces, face => before.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Cone);
        Assert.DoesNotContain(after.Topology.Faces, face => after.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Cone);
        foreach (var body in new[] { before, after })
        {
            Assert.Contains(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Cylinder is { Radius: 4d });
            Assert.Contains(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Plane is { Origin.Z: 4d, Normal.Z: 1d });
        }
    }

    [Theory]
    [InlineData(true, 3d, 3)]
    [InlineData(false, 6d, 2)]
    public void WidenedBoresHaveOneCombinedMouth(bool original, double radius, int topLoops)
    {
        var body = ReadConfiguration("holes-widened-until-merged", original);
        var top = Assert.Single(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Plane is { Origin.Z: 8d, Normal.Z: 1d });
        Assert.Equal(topLoops, top.LoopIds.Count);
        Assert.Contains(body.Topology.Faces, face => body.GetFaceSurface(face.Id).Cylinder is { } wall && wall.Radius == radius);
    }

    [Theory]
    [InlineData("hole-deleted", "Point3(6mm, 1mm, 0mm)", "Point3(10mm, 1mm, 0mm)")]
    [InlineData("boss-deleted", "target: Body.Post", "target: Body.Blank")]
    [InlineData("block-edge-round-deleted", "target: Body.Round", "target: Body.Top")]
    [InlineData("block-two-rounds-deleted", "Body.BackRound, Body.FrontRound", "Body.BackRound, Body.BackRound")]
    [InlineData("shaft-flat-deleted", "target: Body.Flat", "target: Body.Blank")]
    [InlineData("frustum-ring-groove-deleted", "Body.GrooveLower, Body.GrooveFloor, Body.GrooveUpper", "Body.GrooveLower, Body.GrooveUpper")]
    [InlineData("ball-flat-deleted", "target: Body.Flat", "target: Body.Wall")]
    [InlineData("ball-on-plate-root-bevel-deleted", "target: Body.Bevel", "target: Body.Seat")]
    public void RefusesIncompatibleBoundsOrTargets(string fixture, string correct, string wrong)
    {
        var source = Read(fixture);
        Assert.Contains(correct, source);
        var result = FirmamentBuildAndExport.CompileSource(source.Replace(correct, wrong, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("removal-rejected", StringComparison.Ordinal)
            || diagnostic.Message.Contains("Select distinct features", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusesToSuppressARaisedRidgeAsAnAxialGroove()
    {
        var source = Read("shaft-v-groove-deleted").Replace("Radius: 3mm", "Radius: 7mm", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("recess inside", StringComparison.Ordinal));
    }

    [Fact]
    public void ReplacesCountersunkHoleWithSameNamedThroughShaftBeforeMaterialization()
    {
        var source = Read("countersink-deleted");
        var before = FirmamentBuildAndExport.CompileSource(source[..source.IndexOf("  Replace ", StringComparison.Ordinal)] + "}");
        Assert.True(before.IsSuccess, string.Join("\n", before.Diagnostics));
        var starting = Assert.IsType<BrepBody>(before.Value.RuntimeBody);
        Assert.Contains(starting.Topology.Faces, face => starting.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Cone);

        var edited = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(edited.IsSuccess, string.Join("\n", edited.Diagnostics));
        var report = Assert.IsType<FirmamentNativeReplacementReport>(edited.Value.NativeReplacement);
        Assert.Equal("BeforeMaterialization", report.Phase);
        Assert.Equal("Bore", report.Feature);
        Assert.Equal("Hole<Shaft>", report.To);
        Assert.Single(edited.Value.MaterializedFeatures, feature => feature.Kind == "Hole" && feature.Name == "Bore");
        var import = Step242Importer.ImportBody(edited.Value.StepText);
        Assert.True(import.IsSuccess, string.Join("\n", import.Diagnostics));
        var wall = Assert.Single(import.Value.Topology.Faces, face => import.Value.GetFaceSurface(face.Id).Cylinder is not null);
        Assert.Equal(2, import.Value.GetFaceSurface(wall.Id).Cylinder!.Value.Radius, 9);
        Assert.DoesNotContain(import.Value.Topology.Faces, face => import.Value.GetFaceSurface(face.Id).Kind == SurfaceGeometryKind.Cone);
    }

    [Fact]
    public void RefusesCountersinkReplacementThatChangesTheShaft()
    {
        var source = Read("countersink-deleted");
        var replace = source.IndexOf("  Replace ", StringComparison.Ordinal);
        source = source[..replace] + source[replace..].Replace("diameter: 4mm", "diameter: 5mm", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("preserve the bore", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusesToSilentlyReseatThroughHoleWhenSuppressingItsBoss()
    {
        var source = Read("boss-deleted");
        var closeCompose = source.IndexOf("  }", StringComparison.Ordinal);
        source = source.Insert(closeCompose,
            "    Hole<Shaft> Bore { on: Top; center: Point2(0mm, 0mm); diameter: 2mm; end: ThroughAll }\n");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("support or extent", StringComparison.Ordinal));
    }

    private static string Read(string fixture) => File.ReadAllText(
        FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Edit/BrepBench/{fixture}.firmament"));

    private static BrepBody ReadConfiguration(string fixture, bool original)
    {
        var source = Read(fixture);
        if (original) source = source.Replace("<spec: edited>", "<spec: original>", StringComparison.Ordinal);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var imported = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics));
        return imported.Value;
    }
}
