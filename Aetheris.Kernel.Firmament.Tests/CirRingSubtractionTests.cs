using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Surfacing")]
public sealed class CirRingSubtractionTests
{
    private static SdfSubtractNode Pair(double angle, double height = 24)
    {
        var pose = Transform3D.CreateRotationY(double.Pi / 2 - angle * double.Pi / 180)
            * Transform3D.CreateTranslation(new Vector3D(0, .43, .1));
        return new(new SdfTorusNode(6, 2), new SdfTransformNode(new SdfCylinderNode(.82, height), pose));
    }

    // FreeCAD 1.0.2 common-solid volumes. Each band adds a handle, each
    // bounded wall replaces a disk. At 29 degrees volume alone could pass
    // on unmodified stock, so check the removed volume and topology too.
    [Theory, Trait("Category", "Slow")]
    [InlineData(10, 4, -4, 13.85133)]
    [InlineData(11, 3, -2, 13.14174)]
    [InlineData(20, 2, 0, 4.09431)]
    [InlineData(29, 1, 0, .00028924845)]
    [InlineData(30, 0, 0, 0)]
    public void SubtractionSurvivesStepAndMeshesWithTheRightGenus(int degrees, int openings, int euler, double removed)
    {
        var result = CirRingSubtraction.Build(Pair(degrees));
        Assert.True(result.IsSuccess, string.Join(", ", result.Diagnostics));
        var step = Step242Exporter.ExportBody(result.Value);
        Assert.True(step.IsSuccess, string.Join(", ", step.Diagnostics));
        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, string.Join(", ", imported.Diagnostics));
        var before = Check(result.Value, mesh: false);
        var after = Check(imported.Value, mesh: true);
        Assert.InRange(double.Abs(before - after), 0, 1e-5);

        double Check(BrepBody body, bool mesh)
        {
            Assert.True(TopologyGraphValidator.Validate(body.Topology).IsSuccess);
            Assert.True(BrepExportPreflight.Validate(body).IsValid);
            Assert.True(BrepPcurveValidator.Validate(body, 1e-6, requireEveryCoedge: true, samples: 129).IsValid);
            var host = body.Topology.Faces.Single(f => body.TryGetFaceSurfaceGeometry(f.Id, out var s) && s?.Torus != null);
            Assert.Equal(1 + openings, host.LoopIds.Count);
            Assert.True(BrepBoundaryVolume.TryVolume(body, body.Topology.Faces.Select(f => f.Id),
                out var volume, out _, out var reason), reason);
            var loss = 48 * double.Pi * double.Pi - volume;
            Assert.InRange(double.Abs(loss - removed), 0, removed < .001 ? 1e-7 : .002);

            if (!mesh) return volume;
            Assert.True(DisplayClosedMesh.TryBuild(body, out var closed, out var failure), failure);
            Assert.True(TriangleMeshValidator.TryValidateClosed(closed, out var report, out var message), message);
            Assert.True(report.IsConnected && report.IsWatertight && report.IsOutwardOriented);
            Assert.Equal(euler, report.VertexCount - report.TriangleCount / 2);
            Assert.InRange(double.Abs(report.SignedVolume / volume - 1), 0, .01);
            return volume;
        }
    }

    [Fact]
    public void RefusesEnclosureClippedWallsAndSingularContact()
    {
        var ring = new SdfTorusNode(6, 2);
        Assert.False(CirRingSubtraction.Build(new(ring, new SdfCylinderNode(10, 24))).IsSuccess);
        Assert.False(CirRingSubtraction.Build(Pair(0, height: 12)).IsSuccess);
        var tangent = new SdfTransformNode(new SdfCylinderNode(1, 24),
            Transform3D.CreateTranslation(new Vector3D(9, 0, 0)));
        Assert.False(CirRingSubtraction.Build(new(ring, tangent)).IsSuccess);
    }
}
