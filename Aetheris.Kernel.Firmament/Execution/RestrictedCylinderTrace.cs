using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Execution;

/// <summary>Qualify the regular cylinder branches against both CIR discovery
/// bands. The materializer must separately qualify stock, cut direction and clearance.</summary>
internal static class RestrictedCylinderTrace
{
    internal static bool IsCylinder(SdfNode node)
    {
        while (node is SdfTransformNode transform) node = transform.Child;
        return node is SdfCylinderNode;
    }

    internal static SurfaceIntersectionResult Trace(RestrictedFieldDiscovery left, RestrictedFieldDiscovery right)
    {
        var idA = "left/" + left.Field.SourceSurface.Provenance;
        var idB = "right/" + right.Field.SourceSurface.Provenance;
        SurfaceIntersectionResult Deferred(string reason) =>
            new(idA, idB, SurfaceIntersectionClassification.Unsupported, [], null, [reason]);
        if (!left.Complete || !right.Complete) return Deferred("cir-cylinder-discovery-incomplete");
        if (left.Field.Parameterization is not CylinderWallParameterization a ||
            right.Field.Parameterization is not CylinderWallParameterization b)
            return Deferred("cir-cylinder-wall-required");
        if (a.Axis.Cross(a.X).Dot(a.Y) <= 0 || b.Axis.Cross(b.X).Dot(b.Y) <= 0)
            return Deferred("cir-cylinder-reflected-frame");

        var result = BoundedSurfaceIntersector.Intersect(new(idA, Support(a), new(0, double.Tau, 0, a.Axis.Length),
            idB, Support(b), new(0, double.Tau, 0, b.Axis.Length)));
        if (!result.IsSuccess) return result;

        // Test exact traces rather than rounded spline points near cell boundaries.
        // The smaller cylinder may be on either side of the subtraction.
        var swap = a.X.Length < b.X.Length;
        var cellsA = left.Candidates.Select(c => (c.I, c.J)).ToHashSet();
        var cellsB = right.Candidates.Select(c => (c.I, c.J)).ToHashSet();
        foreach (var branch in result.Branches)
        {
            var edge = branch.Curve3D.CertifiedIntersection!;
            var previous = edge.Authority.Domain.Start;
            foreach (var t in edge.Curve.KnotValues)
            {
                if (!Covered(t) || (t > previous && !Covered((previous + t) / 2)))
                    return new(idA, idB, SurfaceIntersectionClassification.NumericalFailure, [], null,
                        ["cir-cylinder-trace-outside-discovery"]);
                previous = t;
            }

            bool Covered(double t)
            {
                var h = edge.Authority.EvaluateHostPcurve(t);
                var k = edge.Authority.EvaluateToolPcurve(t);
                return cellsA.Contains(Cell(swap ? k : h, a, left.Divisions)) &&
                       cellsB.Contains(Cell(swap ? h : k, b, right.Divisions));
            }
        }
        return result with { Diagnostics = [.. result.Diagnostics, "cir-cylinder-trace-both-walls-checked"] };
    }

    private static SurfaceGeometry Support(CylinderWallParameterization wall) =>
        SurfaceGeometry.FromCylinder(new CylinderSurface(wall.Bottom, Direction3D.Create(wall.Axis),
            wall.X.Length, Direction3D.Create(wall.X)));

    private static (int, int) Cell(CylinderIntersectionUv uv, CylinderWallParameterization wall, int divisions)
    {
        var turn = uv.U / double.Tau;
        var u = turn - double.Floor(turn);
        return ((int)(u * divisions) % divisions, (int)(uv.V / wall.Axis.Length * divisions));
    }
}
