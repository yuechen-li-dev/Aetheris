using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Tests.Step242;

namespace Aetheris.Kernel.Core.Tests.Brep;

internal static class TestStock
{
    public static BrepBody Import(string name)
    {
        var result = Step242Corpus.Import($"testdata/step242/golden/stock/{name}.step");
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        return result.Value;
    }

    public static BrepBody DrilledPlate(double width, double depth, double thickness, double radius)
    {
        var plate = BrepPrimitives.CreateBox(width, depth, thickness).Value;
        var source = Step242Importer.ImportBody(Step242Exporter.ExportBody(plate).Value).Value;
        var top = source.Topology.Faces.Single(f => source.GetFaceSurface(f.Id).Plane?.Normal.Z > .99);
        var bottom = source.Topology.Faces.Single(f => source.GetFaceSurface(f.Id).Plane?.Normal.Z < -.99);
        var cut = BrepThroughHoleRevision.TryInsertZ(source, top.Id, bottom.Id, new(0, 0, thickness / 2), 2 * radius);
        Assert.True(cut.IsSuccess, string.Join(" | ", cut.Diagnostics.Select(d => d.Message)));
        return cut.Value.Body;
    }

    public static BrepBody LShape() => Extrude(0, 1,
        [new(0, 0), new(4, 0), new(4, 2), new(2, 2), new(2, 4), new(0, 4)]);

    public static BrepBody Box(AxisAlignedBoxExtents box) => Extrude(box.MinZ, box.MaxZ - box.MinZ,
        [new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY)]);

    private static BrepBody Extrude(double z, double height, ProfilePoint2D[] points)
    {
        var frame = new ExtrudeFrame3D(new Point3D(0, 0, z), Direction3D.Create(new Vector3D(0, 0, 1)),
            Direction3D.Create(new Vector3D(1, 0, 0)));
        return BrepExtrude.Create(PolylineProfile2D.Create(points).Value, frame, height).Value;
    }
}
