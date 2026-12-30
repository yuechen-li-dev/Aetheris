using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Tests.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Tests.Brep.Features;

public sealed class BrepThroughHoleInsertionTests
{
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(-1, 1, 0)]
    [InlineData(1, 2, 0)]
    [InlineData(-1, 0, 12)]
    [InlineData(1, 1, 12)]
    [InlineData(-1, 2, 12)]
    public void ProfiledDrillReopensFromEitherSide(int sign, int style, int blind)
    {
        var blank = Reopen(BrepPrimitives.CreateBox(20, 20, 20).Value);
        var entry = blank.Topology.Faces.Single(f => blank.GetFaceSurface(f.Id).Plane is { } p &&
            System.Math.Abs(p.Normal.ToVector().Z) > .99 && p.Origin.Z * sign > 0);
        var profile = new BoreProfile(blind == 0 ? null : blind, style == 0 ? null : 10, style == 1 ? 3 : null, style == 2 ? 90 : null);
        var cut = BrepThroughHoleRevision.DrillThrough(blank, entry.Id, new(0, 0, sign * 10), 6, .001, .1, profile);
        Assert.True(cut.IsSuccess, string.Join(" | ", cut.Diagnostics.Select(d => d.Message)));
        var opened = Reopen(cut.Value.Body);
        if (style != 0 || blind != 0)
        {
            var found = Assert.Single(BrepThroughHoleRevision.DiscoverBores(opened, .001));
            Assert.Equal(sign, found.Sign);
            Assert.Equal(profile.Family, found.Profile.Family);
            Assert.Equal(blind == 0 ? 20 : blind, found.Depth, 7);
            var low = sign > 0 ? 10 - found.Depth : -10;
            var restored = BrepThroughHoleRevision.FillBore(opened, found,
                new(new(-6,-6,low), new(6,6,low + found.Depth)), .001);
            Assert.Equal(6, Reopen(restored).Topology.Faces.Count());
        }
        Assert.Equal(7 + (style == 0 ? 0 : style == 1 ? 2 : 1) + (blind == 0 ? 0 : 1), opened.Topology.Faces.Count());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, -1)]
    [InlineData(2, 1)]
    public void PlanarDrillReopensAcrossPrincipalAxes(int axis, int sign)
    {
        var blank = Reopen(BrepPrimitives.CreateBox(20, 20, 20).Value);
        var n = new Vector3D(axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0);
        var entry = blank.Topology.Faces.Single(f =>
            blank.GetFaceSurface(f.Id).Plane is { } plane &&
            plane.Normal.ToVector().Cross(n).Length < 1e-8 && (plane.Origin - new Point3D(0,0,0)).Dot(n) > 0);
        var center = new Point3D(0,0,0) + n * 10;
        var result = BrepThroughHoleRevision.DrillThrough(blank, entry.Id, center, 6, .001, .1);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var text = Step242Exporter.ExportBody(result.Value.Body).Value;
        Assert.Contains("ORIENTED_EDGE('',*,*,#", text);
        Assert.DoesNotContain("ORIENTED_EDGE($,$,$,", text);
        var bore = Assert.Single(BrepThroughHoleRevision.Discover(Reopen(result.Value.Body)).Candidates);
        Assert.Equal(axis, bore.AxisIndex);
        Assert.Equal(6, bore.Diameter, 6);
    }

    [Theory]
    [InlineData(.0001, -1)]
    [InlineData(.0001, 1)]
    [InlineData(.009, -1)]
    [InlineData(.009, 1)]
    public void DistantEndpointDriftSurvivesBothBoreOrdersAndThreeStepCycles(double declared, int first)
    {
        var source = DriftedPlate(BrepPrimitives.CreateBox(1200, 30, 8).Value, declared);
        var (entry, exit) = Supports(source);
        Assert.Equal(.007, source.ImportQualification!.MaximumEndpointGapMillimetres, 9);
        var strict = BrepThroughHoleRevision.TryInsert(source, entry, exit, new(first, 0, 4), 1, .001);
        Assert.False(strict.IsSuccess);
        var body = source;
        foreach (var x in new[] { first, -first })
        {
            var result = BrepThroughHoleRevision.TryInsert(body, entry, exit, new(x, 0, 4), 1, .01);
            Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
            body = result.Value.Body;
            Assert.NotNull(body.BoundaryEvidence);
            Assert.Equal(declared, body.BoundaryEvidence.SourceDistanceAccuracyMillimetres);
            Assert.Equal(.01, body.BoundaryEvidence.ValidationToleranceMillimetres);
            Assert.Equal(.007, body.BoundaryEvidence.MaximumEndpointGapMillimetres, 9);
            Assert.Equal(.007, body.BoundaryEvidence.MaximumRetainedAllowanceMillimetres, 9);
            var check = BrepExportPreflight.Validate(body, .001, allowMeasuredSourceGaps: true);
            Assert.True(check.IsValid, string.Join(" | ", check.Diagnostics.Select(d => d.Message).Distinct()));
        }
        for (int cycle = 0; cycle < 3; cycle++)
        {
            body = ReadPlate(WritePlate(body, allowMeasured: cycle != 1));
            Assert.Equal(double.Max(declared, .007), body.ImportQualification!.SourceDistanceAccuracyMillimetres!.Value, 9);
            Assert.Equal(.007, body.ImportQualification.MaximumEndpointGapMillimetres, 9);
            Assert.Equal(8, body.Topology.Faces.Count());
            Assert.Equal(new[] { -1d, 1d }, BoreCentres(body));
            Assert.True(BrepThroughHoleRevision.Discover(body, .01).Qualified);
            Assert.False(BrepThroughHoleRevision.Discover(body, .001).Qualified);
        }
        Assert.Equal(6, source.Topology.Faces.Count());
    }

    [Fact]
    public void RemoteDriftDoesNotFuseARealFourMicronWebOrAllowAnotherOverlappingCut()
    {
        var stock = Reopen(BrepPrimitives.CreateBox(1200, 30, 8).Value);
        var (entry, exit) = Supports(stock);
        foreach (var x in new[] { 0, 1.004 })
        {
            var cut = BrepThroughHoleRevision.TryInsert(stock, entry, exit, new(x, 0, 4), 1, .0001, .001);
            Assert.True(cut.IsSuccess, string.Join(" | ", cut.Diagnostics.Select(d => d.Message)));
            stock = cut.Value.Body;
        }
        var source = DriftedPlate(stock, .0001);
        (entry, exit) = Supports(source);
        var before = WritePlate(source);
        var blocked = BrepThroughHoleRevision.TryInsert(source, entry, exit, new(.502, 0, 4), .1, .01);
        Assert.False(blocked.IsSuccess);
        Assert.Contains(blocked.Diagnostics, d => d.Message.Contains("material domain"));
        Assert.Equal(before, WritePlate(source));
        var revised = BrepThroughHoleRevision.TryInsert(source, entry, exit, new(10, 0, 4), 1, .01);
        Assert.True(revised.IsSuccess, string.Join(" | ", revised.Diagnostics.Select(d => d.Message)));
        var reopened = ReadPlate(WritePlate(revised.Value.Body));
        Assert.Equal(new[] { 0d, 1.004, 10d }, BoreCentres(reopened));
        Assert.All(reopened.Topology.Faces.Select(f => reopened.GetFaceSurface(f.Id).Cylinder).OfType<CylinderSurface>(),
            cylinder => Assert.Equal(.5, cylinder.Radius, 10));
    }

    [Fact]
    public void ShorteningAnEdgeCarriesOnlyTheUnchangedEnd()
    {
        var source = DriftedPlate(BrepPrimitives.CreateBox(1200, 30, 8).Value, .0001);
        var selected = source.Topology.Edges.Single(e => AtCorner(e.StartVertexId) && AtCorner(e.EndVertexId));
        bool AtCorner(VertexId id) => source.TryGetVertexPoint(id, out var p) && p.X == -600 && p.Y == -15;
        var result = BrepImportedEdgeFinish.TryApply(source, selected.Id, ImportedEdgeFinishKind.Chamfer, 1, .01);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var body = result.Value.Body;
        var shortened = body.Topology.Edges.Single(e => AtOriginal(e.StartVertexId) && AtCut(e.EndVertexId)
            || AtCut(e.StartVertexId) && AtOriginal(e.EndVertexId));
        bool AtOriginal(VertexId id) => body.TryGetVertexPoint(id, out var p) && p.X == -600.007 && p.Y == 15;
        bool AtCut(VertexId id) => body.TryGetVertexPoint(id, out var p) && p.Y == -14 && p.Z == -4;
        var binding = body.Bindings.GetEdgeBinding(shortened.Id);
        var trim = binding.TrimInterval!.Value;
        var budget = body.BoundaryEvidence!;
        var low = binding.OrientedEdgeSense ? shortened.StartVertexId : shortened.EndVertexId;
        var high = binding.OrientedEdgeSense ? shortened.EndVertexId : shortened.StartVertexId;
        Assert.Equal(AtOriginal(low) ? .007 : 0, budget.Allowance(binding.CurveGeometryId, low, trim.Start), 9);
        Assert.Equal(AtOriginal(high) ? .007 : 0, budget.Allowance(binding.CurveGeometryId, high, trim.End), 9);
        Assert.True(BrepExportPreflight.Validate(body, .001, allowMeasuredSourceGaps: true).IsValid);
        Assert.Equal(.007, ReadPlate(WritePlate(body)).BoundaryEvidence!.MaximumEndpointGapMillimetres, 9);
    }

    private static double[] BoreCentres(BrepBody body) => body.Topology.Faces
        .Select(f => body.GetFaceSurface(f.Id).Cylinder).Where(c => c.HasValue)
        .Select(c => c!.Value.Origin.X).Order().ToArray();

    private static BrepBody DriftedPlate(BrepBody plate, double declared)
    {
        // Point entities are interned. Offset the vertex alone, never a shared line or plane origin.
        var text = Step242Exporter.ExportBody(plate, new Step242ExportOptions { DistanceAccuracyMillimetres = declared }).Value;
        var id = text.Split('\n').Single(line => line.Contains("=CARTESIAN_POINT($,(-600,15,-4))")).Split('=')[0];
        var vertex = text.Split('\n').Single(line => line.Contains($"=VERTEX_POINT($,{id})"));
        return ReadPlate(text.Replace(vertex, "#999999=CARTESIAN_POINT($,(-600.007,15,-4));\n" +
            vertex.Replace($"$,{id})", "$,#999999)", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    private static string WritePlate(BrepBody body, bool allowMeasured = true)
    {
        var exported = Step242Exporter.ExportBody(body, new Step242ExportOptions
        {
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce,
            ImportedRecoveryToleranceMillimetres = .01, AllowMeasuredSourceGaps = allowMeasured
        });
        Assert.True(exported.IsSuccess, string.Join(" | ", exported.Diagnostics.Select(d => d.Message)));
        return exported.Value;
    }

    private static BrepBody ReadPlate(string text)
    {
        var result = Step242Importer.ImportBody(text, new ImportPolicy(PcurveQualificationToleranceMillimetres: .01));
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        return result.Value;
    }

    [Fact]
    public void ImportedPlateGainsABoreAndKeepsItsExistingTopologyAndGeometry()
    {
        var source = Reopen(BrepPrimitives.CreateBox(40, 30, 8).Value);
        var (entry, exit) = Supports(source);
        var original = Step242Exporter.ExportBody(source).Value;
        var inserted = BrepThroughHoleRevision.TryInsert(source, entry, exit, new(-8, 2, 4), 6);
        Assert.True(inserted.IsSuccess, string.Join(" | ", inserted.Diagnostics.Select(item => item.Message)));

        var (body, region, wall, _, _) = inserted.Value;
        Assert.InRange((region.Bounds.Min - new Point3D(-11.1, -1.1, -4)).Length, 0, 1e-9);
        Assert.InRange((region.Bounds.Max - new Point3D(-4.9, 5.1, 4)).Length, 0, 1e-9);
        Assert.Equal(3.1, region.ClearanceRadius, 10);
        Assert.Equal(source.Topology.Faces.Count() + 1, body.Topology.Faces.Count());
        Assert.Equal(source.Topology.Vertices.Count() + 2, body.Topology.Vertices.Count());
        Assert.Equal(source.Topology.Edges.Count() + 3, body.Topology.Edges.Count());
        Assert.False(body.Bindings.GetFaceBinding(wall).Orientation.IsAlignedWithSurface);
        Assert.Equal(3, body.GetFaceSurface(wall).Cylinder!.Value.Radius, 10);
        Assert.Null(body.Bindings.GetFaceBinding(wall).SourceStepEntityId);
        foreach (var face in source.Topology.Faces)
        {
            var loops = body.Topology.GetFace(face.Id).LoopIds;
            Assert.Equal(face.LoopIds, loops.Take(face.LoopIds.Count));
            Assert.Equal(face.LoopIds.Count + (face.Id == entry || face.Id == exit ? 1 : 0), loops.Count);
            Assert.Equal(source.Bindings.GetFaceBinding(face.Id), body.Bindings.GetFaceBinding(face.Id));
            Assert.Same(source.GetFaceSurface(face.Id), body.GetFaceSurface(face.Id));
        }
        foreach (var edge in source.Topology.Edges)
        {
            Assert.Equal(edge, body.Topology.GetEdge(edge.Id));
            Assert.Equal(source.Bindings.GetEdgeBinding(edge.Id), body.Bindings.GetEdgeBinding(edge.Id));
            Assert.Same(source.GetEdgeCurve(edge.Id), body.GetEdgeCurve(edge.Id));
        }
        foreach (var loop in source.Topology.Loops) Assert.Equal(loop, body.Topology.GetLoop(loop.Id));
        foreach (var use in source.Topology.Coedges) Assert.Equal(use, body.Topology.GetCoedge(use.Id));
        foreach (var vertex in source.Topology.Vertices)
        {
            Assert.Equal(vertex, body.Topology.GetVertex(vertex.Id));
            Assert.True(source.TryGetVertexPoint(vertex.Id, out var originalPoint));
            Assert.True(body.TryGetVertexPoint(vertex.Id, out var retainedPoint));
            Assert.Equal(originalPoint, retainedPoint);
        }
        foreach (var binding in source.Bindings.PcurveBindings)
            Assert.Equal(binding, body.Bindings.GetPcurveBinding(binding.CoedgeId));
        Assert.Equal(original, Step242Exporter.ExportBody(source).Value);

        var reopened = Reopen(body);
        var cylinder = Assert.Single(reopened.Topology.Faces
            .Select(face => reopened.GetFaceSurface(face.Id).Cylinder).OfType<CylinderSurface>());
        Assert.Equal(3, cylinder.Radius, 10);
        Assert.Equal(-8, cylinder.Origin.X, 10);
        Assert.Equal(2, cylinder.Origin.Y, 10);
    }

    [Fact]
    public void EnvelopeRejectsBreakoutAndExistingBoresButAllowsASeparatedSecondBore()
    {
        var blank = Reopen(BrepPrimitives.CreateBox(40, 30, 8).Value);
        var (entry, exit) = Supports(blank);
        var breakout = BrepThroughHoleRevision.TryInsert(blank, entry, exit, new(18, 0, 4), 6);
        Assert.False(breakout.IsSuccess);
        Assert.Contains(breakout.Diagnostics, item => item.Message.Contains("support boundary"));
        var tangent = BrepThroughHoleRevision.TryInsert(blank, entry, exit, new(17, 0, 4), 6);
        Assert.False(tangent.IsSuccess);
        var outside = BrepThroughHoleRevision.TryInsert(blank, entry, exit, new(23, 0, 4), 6);
        Assert.False(outside.IsSuccess);
        Assert.Contains(outside.Diagnostics, item => item.Message.Contains("material domain"));
        var first = BrepThroughHoleRevision.TryInsert(blank, entry, exit, new(-8, 0, 4), 6);
        Assert.True(first.IsSuccess, string.Join(" | ", first.Diagnostics.Select(item => item.Message)));
        var stock = Reopen(first.Value.Body);
        (entry, exit) = Supports(stock);
        var original = Step242Exporter.ExportBody(stock).Value;
        var collision = BrepThroughHoleRevision.TryInsert(stock, entry, exit, new(-3, 0, 4), 6);
        Assert.False(collision.IsSuccess);
        Assert.Contains(collision.Diagnostics, item => item.Message.Contains("support boundary or opening"));
        Assert.Equal(original, Step242Exporter.ExportBody(stock).Value);
        // The axis-aligned envelope overlaps the first bore's bounds in both
        // radial coordinates. The two circular footprints still have clearance.
        var separated = BrepThroughHoleRevision.TryInsert(stock, entry, exit, new(-3.6, 4.4, 4), 6);
        Assert.True(separated.IsSuccess, string.Join(" | ", separated.Diagnostics.Select(item => item.Message)));
        var reopened = Reopen(separated.Value.Body);
        Assert.Equal(2, reopened.Topology.Faces.Count(face => reopened.GetFaceSurface(face.Id).Cylinder is not null));
    }

    [Fact]
    public void ImportedRoundStockAdmitsAConcentricBoreAndRejectsInsufficientRimClearance()
    {
        var stock = Step242Corpus.Body("testdata/step242/handcrafted/baseline/cylinder.step");
        var stations = stock.Topology.Faces.Select(face => stock.GetFaceSurface(face.Id).Plane)
            .OfType<PlaneSurface>().Select(plane => plane.Origin.Z).Order().ToArray();
        var entry = SupportAt(stock, stations[^1]);
        var exit = SupportAt(stock, stations[0]);
        var witness = BrepThroughHoleRevision.TryInsert(stock, entry, exit, new(0, 0, stations[^1]), .2);
        Assert.True(witness.IsSuccess, string.Join(" | ", witness.Diagnostics.Select(item => item.Message)));
        var reopened = Reopen(witness.Value.Body);
        var radii = reopened.Topology.Faces.Select(face => reopened.GetFaceSurface(face.Id).Cylinder)
            .OfType<CylinderSurface>().Select(cylinder => cylinder.Radius).Order().ToArray();
        Assert.Collection(radii, radius => Assert.Equal(.1, radius, 10), radius => Assert.Equal(.5, radius, 10));

        var nearRim = BrepThroughHoleRevision.TryInsert(stock, entry, exit, new(.35, 0, stations[^1]), .2);
        Assert.False(nearRim.IsSuccess);
        Assert.Contains(nearRim.Diagnostics, item => item.Message.Contains("support boundary"));
    }

    private static (FaceId Entry, FaceId Exit) Supports(BrepBody body) =>
        (SupportAt(body, 4), SupportAt(body, -4));

    private static FaceId SupportAt(BrepBody body, double z) => body.Topology.Faces.Single(face =>
        body.GetFaceSurface(face.Id).Plane is { } plane && double.Abs(plane.Normal.Z) > .99 && double.Abs(plane.Origin.Z - z) < 1e-8).Id;

    private static BrepBody Reopen(BrepBody body)
    {
        var exported = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
        Assert.True(exported.IsSuccess, string.Join(" | ", exported.Diagnostics.Select(item => item.Message)));
        var imported = Step242Importer.ImportBody(exported.Value);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        return imported.Value;
    }
}
