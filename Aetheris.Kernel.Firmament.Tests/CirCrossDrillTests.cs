using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.Materializer;
using Xunit.Abstractions;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class CirCrossDrillTests(ITestOutputHelper output)
{
    private static Transform3D Pose(bool moved) => moved
        ? Transform3D.CreateRotationX(.41) * Transform3D.CreateRotationY(.77) * Transform3D.CreateTranslation(new Vector3D(8, 13, -5))
        : Transform3D.Identity;

    private static SdfSubtractNode Pair(double radius, double length = 30, double offset = 0, bool moved = false, double eccentricity = 0)
    {
        var pose = Pose(moved);
        var stock = new SdfTransformNode(new SdfTransformNode(new SdfCylinderNode(5, 20),
            Transform3D.CreateRotationY(double.Pi / 2)), pose);
        var cutter = new SdfTransformNode(new SdfTransformNode(new SdfCylinderNode(radius, length),
            Transform3D.CreateRotationZ(.62) * Transform3D.CreateTranslation(new Vector3D(offset, eccentricity, 0))), pose);
        return new(stock, cutter);
    }

    [Theory]
    [InlineData(.1, 0, false)]
    [InlineData(3, 0, false)]
    [InlineData(1.25, 4, true)]
    [InlineData(4.99999, 0, false)]
    [InlineData(1.25, 3, true, 2.5)]
    [InlineData(1.25, -3, false, -2.5)]
    [InlineData(1, 0, false, 3.99999)]
    [InlineData(1, 0, false, -3.99999)]
    [InlineData(1, 2, false, 3.5, 9)]
    public void CrossDrillRoundTrips(double radius, double offset, bool moved, double eccentricity = 0, double length = 30)
    {
        var result = CirBrepMaterializer.TryMaterialize(Pair(radius, length, offset, moved, eccentricity));
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("subtract_cylinder_cross_drill", result.SelectedStrategy);
        Assert.Contains("cir-cylinder-trace-both-walls-checked", result.Correspondence!.ProvenanceChain);
        var wall = Assert.Single(result.Correspondence.Descendants, d => d.Role == SemanticTopologyRole.HoleWallFace);
        Assert.Equal(radius, result.Body!.Geometry.GetSurface(result.Body.Bindings.GetFaceBinding(wall.Face!.Value).SurfaceGeometryId).Cylinder!.Value.Radius, 10);
        var step = Step242Exporter.ExportBody(result.Body);
        Assert.True(step.IsSuccess, string.Join("; ", step.Diagnostics));
        Assert.Equal(step.Value, Step242Exporter.ExportBody(result.Body).Value);
        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Diagnostics));
        var expected = double.Pi * 25 * 20 - RemovedVolume(radius, eccentricity);
        foreach (var body in new[] { result.Body, imported.Value })
        {
            Assert.True(TopologyGraphValidator.Validate(body.Topology).IsSuccess);
            Assert.Equal(4, body.Topology.Faces.Count());
            // Volume alone cannot distinguish the two signs of eccentricity.
            var bore = body.Bindings.FaceBindings.Select(f => body.Geometry.GetSurface(f.SurfaceGeometryId).Cylinder)
                .Single(s => s.HasValue && double.Abs(s.Value.Radius - radius) < 1e-8)!.Value;
            var origin = Pose(moved).Inverse().Apply(bore.Origin);
            Assert.Equal(offset, origin.X, 8);
            Assert.Equal(eccentricity, origin.Y, 8);
            Assert.Equal(2, body.Bindings.FaceBoundaryRoleBindings.Count(b => b.Role == FaceBoundaryRole.Inner));
            Assert.All(body.Topology.Edges, edge =>
            {
                var uses = body.Topology.Coedges.Where(c => c.EdgeId == edge.Id).ToArray();
                Assert.Equal(2, uses.Length);
                Assert.NotEqual(uses[0].IsReversed, uses[1].IsReversed);
            });
            var evidence = BrepPcurveValidator.Validate(body, 1e-6, requireEveryCoedge: true, samples: 257);
            Assert.True(evidence.IsValid, string.Join("; ", evidence.Diagnostics));
            Assert.True(BrepExportPreflight.Validate(body).IsValid);
            Assert.True(BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(f => f.Id), out var mass, out var reason), reason);
            output.WriteLine($"volume={mass.Volume:R} expected={expected:R} lift={evidence.MaximumReconstructionDeviation:R}");
            Assert.InRange(double.Abs(mass.Volume - expected), 0, 1e-4);
            Assert.True(DisplayClosedMesh.TryBuild(body, out var mesh, out var issue), issue);
            Assert.True(TriangleMeshValidator.TryValidateClosed(mesh, out var report, out var error), error);
            Assert.True(report.IsWatertight && report.IsOutwardOriented && report.IsConnected);
        }
    }

    [Fact]
    public void LocalSplicePreservesCapsAndUsesTheQualifiedEdges()
    {
        var root = Pair(3);
        RestrictedFieldDiscovery Wall(SdfNode node, SubtractOperandSide side)
        {
            var source = SourceSurfaceExtractor.Extract(node).Descriptors.Single(s => s.Family == SurfacePatchFamily.Cylindrical);
            return RestrictedFieldDiscovery.Discover(SurfaceRestrictedFieldFactory.ForSubtractSource(root, source, side), 8);
        }
        var trace = RestrictedCylinderTrace.Trace(Wall(root.Left, SubtractOperandSide.Left),
            Wall(root.Right, SubtractOperandSide.Right));
        var fits = trace.Branches.Select(b => b.CylinderFit!).ToDictionary(p => p.Edge.Authority.Branch);
        var pos = fits[CylinderIntersectionBranch.PositiveCutterAxis];
        var neg = fits[CylinderIntersectionBranch.NegativeCutterAxis];
        var a = pos.Edge.Authority;
        var seam = Direction3D.Create(a.Host.Axis.ToVector().Cross(a.Tool.Axis.ToVector()));
        var source = BrepDiametralCrossHole.PrepareStock(new CylinderSurface(a.Host.Origin, a.Host.Axis, a.Host.Radius, seam), 20);
        var before = Step242Exporter.ExportBody(source.Body).Value;
        Assert.False(BrepDiametralCrossHole.Apply(source, pos, pos, ToleranceContext.Default).IsSuccess);
        var edit = BrepDiametralCrossHole.Apply(source, pos, neg, ToleranceContext.Default);
        Assert.True(edit.IsSuccess, string.Join("; ", edit.Diagnostics));
        Assert.Equal(before, Step242Exporter.ExportBody(source.Body).Value);
        foreach (var face in source.Body.Topology.Faces.Where(f => f.Id != source.Wall))
            Assert.Same(face, edit.Value.Topology.GetFace(face.Id));
        foreach (var use in source.Body.Topology.Coedges)
        {
            Assert.Same(use, edit.Value.Topology.GetCoedge(use.Id));
            Assert.Equal(source.Body.Bindings.GetPcurveBinding(use.Id), edit.Value.Bindings.GetPcurveBinding(use.Id));
        }
        foreach (var fit in fits.Values)
            Assert.Equal(2, edit.Value.Bindings.EdgeBindings.Count(e =>
                ReferenceEquals(fit.Edge, edit.Value.Geometry.GetCurve(e.CurveGeometryId).CertifiedIntersection)));
    }

    [Fact]
    public void NonRigidOrObliqueFramesAreRefused()
    {
        var root = Pair(3);
        foreach (var transform in new[] { Transform3D.CreateScale(1.2), Transform3D.CreateRotationY(.1) })
        {
            var result = CirBrepMaterializer.TryMaterialize(new SdfSubtractNode(root.Left, new SdfTransformNode(root.Right, transform)));
            Assert.False(result.IsSuccess);
            Assert.Null(result.Body);
        }
    }

    // At transverse distance y the removed section is a rectangle of two chord lengths.
    // Substitute y=e+r sin(t) to integrate smoothly at the endpoint.
    private static double RemovedVolume(double r, double eccentricity)
    {
        const int n = 4096;
        var dt = double.Pi / n;
        var volume = 0d;
        for (var i = 0; i < n; i++)
        {
            var (s, c) = double.SinCos((i + .5) * dt - double.Pi / 2);
            var y = eccentricity + r * s;
            volume += 4 * r * r * c * c * double.Sqrt(25 - y * y) * dt;
        }
        return volume;
    }

    [Theory]
    [InlineData(1, 30, 0, 4)]
    [InlineData(1, 30, 0, -4.1)]
    [InlineData(1, 8.5, 0, 3.5)]
    [InlineData(5, 30, 0)]
    [InlineData(5.00001, 30, 0)]
    [InlineData(3, 9, 0)]
    [InlineData(3, 10, 0)]
    [InlineData(3, 30, 7)]
    [InlineData(3, 30, 16)]
    public void IncompleteOrInvertedSubtractionIsNeverEmitted(double radius, double length, double offset, double eccentricity = 0)
    {
        var result = CirBrepMaterializer.TryMaterialize(Pair(radius, length, offset, eccentricity: eccentricity));
        Assert.False(result.IsSuccess);
        Assert.Null(result.Body);
        Assert.NotEmpty(result.Diagnostics);
    }
}
