using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep;

/// <summary>Exact native ellipsoid stock with explicit shared octant boundaries.</summary>
public static class EllipsoidPrimitive
{
    public static KernelResult<BrepBody> Create(double radiusX, double radiusY, double radiusZ)
        => Create(radiusX, radiusY, radiusZ, upperHalf: false);

    public static KernelResult<BrepBody> Create(double radiusX, double radiusY, double radiusZ, bool upperHalf)
        => Build(radiusX, radiusY, radiusZ, upperHalf, null);

    internal static KernelResult<BrepBody> CreateWithCavity(double equatorial, double polar, BSpline3Curve meridian)
        => Build(equatorial, equatorial, polar, false, meridian);

    private static KernelResult<BrepBody> Build(double radiusX, double radiusY, double radiusZ, bool upperHalf,
        BSpline3Curve? cavity)
    {
        if (new[] { radiusX, radiusY, radiusZ }.Any(r => !double.IsFinite(r) || r <= 1e-7 || r > 1e100))
            return KernelResult<BrepBody>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                "EllipsoidRadiiInvalid: radii must be finite positive X/Y/Z semiaxes above the kernel construction tolerance and within finite engineering range.", "Ellipsoid.Admission")]);

        // Eight native quadric octants project exactly to rational quadratic
        // STEP patches. Shared equator/meridian edges close the engineering shell.
        var builder = new TopologyBuilder(); var geometry = new BrepGeometryStore(); var bindings = new BrepBindingModel();
        var positions = new Dictionary<VertexId, Point3D>();
        var writer = new ShellWriter(builder, geometry, bindings, positions);
        var outer = writer.Quadric(radiusX, radiusY, radiusZ, upperHalf);
        BrepBodyShellRepresentation? shells = null;
        if (cavity is { } meridian)
        {
            shells = new(outer, [writer.Parallel(meridian, true)]) { InnerFacesPointIntoVoid = true };
            builder.AddBody(shells.OrderedShellIds);
        }
        else builder.AddBody([outer]);
        return KernelResult<BrepBody>.Success(new(builder.Model, geometry, bindings, positions, shellRepresentation: shells));
    }

    internal static BrepBody CreateParallel(BSpline3Curve meridian)
    {
        var builder = new TopologyBuilder();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var positions = new Dictionary<VertexId, Point3D>();
        var writer = new ShellWriter(builder, geometry, bindings, positions);
        builder.AddBody([writer.Parallel(meridian, false)]);
        return new(builder.Model, geometry, bindings, positions);
    }

    internal sealed class ShellWriter(TopologyBuilder builder, BrepGeometryStore geometry, BrepBindingModel bindings,
        Dictionary<VertexId, Point3D> positions)
    {
        private readonly List<FaceId> faces = [];

        internal ShellId Quadric(double radiusX, double radiusY, double radiusZ, bool upperHalf)
        {
            (double X, double Y)[] longitude = [(1, 0), (0, 1), (-1, 0), (0, -1)];
            var equator = longitude.Select(p => AddVertex(new(radiusX * p.X, radiusY * p.Y, 0))).ToArray();
            var north = AddVertex(new(0, 0, radiusZ));
            var south = upperHalf ? default : AddVertex(new(0, 0, -radiusZ));
            var ring = Enumerable.Range(0, 4).Select(i => Arc(equator[i], equator[(i + 1) % 4])).ToArray();
            var upper = equator.Select(v => Arc(v, north)).ToArray();
            var lower = upperHalf ? [] : equator.Select(v => Arc(v, south)).ToArray();
            for (var i = 0; i < 4; i++) foreach (var top in new[] { true, false })
            {
                if (upperHalf && !top) continue;
                var a = longitude[i];
                var surface = new EllipsoidSurface(Point3D.Origin, Direction3D.Create(new Vector3D(0, 0, 1)),
                    Direction3D.Create(new Vector3D(a.X, a.Y, 0)), i % 2 == 0 ? radiusX : radiusY,
                    i % 2 == 0 ? radiusY : radiusX, radiusZ, top);
                (EdgeId Edge, bool Reverse)[] uses = top
                    ? [(ring[i], false), (upper[(i + 1) % 4], false), (upper[i], true)]
                    : [(ring[i], true), (lower[i], false), (lower[(i + 1) % 4], true)];
                AddFace(SurfaceGeometry.FromEllipsoid(surface), uses);
            }
            if (upperHalf)
                AddFace(SurfaceGeometry.FromPlane(new(Point3D.Origin, Direction3D.Create(new Vector3D(0, 0, -1)),
                        Direction3D.Create(new Vector3D(1, 0, 0)))), ring.Reverse().Select(edge => (edge, true)).ToArray());
            return builder.AddShell(faces.ToArray());
        }

        internal ShellId Parallel(BSpline3Curve meridian, bool cavity)
        {
            faces.Clear();
            var axis = Direction3D.Create(new Vector3D(0, 0, 1));
            var rim = meridian.ControlPoints[^1];
            var join = AddVertex(rim);
            var circle = CurveGeometry.FromCircle(new(Point3D.Origin, axis, rim.X, Direction3D.Create(new(1, 0, 0))));
            var ringDomain = new ParameterInterval(0, double.Tau);
            var waist = AddEdge(join, join, circle, ringDomain);
            var domain = new ParameterInterval(meridian.DomainStart, meridian.DomainEnd);
            foreach (var top in new[] { true, false })
            {
                var curve = top ? meridian : new BSpline3Curve(meridian.Degree,
                    meridian.ControlPoints.Select(p => new Point3D(p.X, p.Y, -p.Z)).ToArray(),
                    meridian.KnotMultiplicities, meridian.KnotValues, meridian.CurveForm, false, false, meridian.KnotSpec);
                var directrix = CurveGeometry.FromBSpline(curve);
                var seam = AddEdge(AddVertex(curve.ControlPoints[0]), join, directrix, domain);
                // The pole-to-equator sweeps share one rim. A cavity reverses both uses.
                var aligned = top == cavity;
                var surface = SurfaceGeometry.FromSurfaceOfRevolution(new(directrix, Point3D.Origin, axis));
                var (ids, face, support) = AddFace(surface, [(seam, false), (waist, aligned), (seam, true)], aligned);
                var u = aligned ? double.Tau : 0d;
                bindings.AddPcurveBinding(new(ids[0], face, support, PcurveGeometry.Line(domain, new(u, domain.Start), new(u, domain.End))));
                bindings.AddPcurveBinding(new(ids[1], face, support, PcurveGeometry.Line(ringDomain, new(0, domain.End), new(double.Tau, domain.End))));
                u = double.Tau - u;
                bindings.AddPcurveBinding(new(ids[2], face, support, PcurveGeometry.Line(domain, new(u, domain.Start), new(u, domain.End))));
            }
            return builder.AddShell(faces.ToArray());
        }

        private (CoedgeId[], FaceId, SurfaceGeometryId) AddFace(SurfaceGeometry surface, IReadOnlyList<(EdgeId Edge, bool Reverse)> uses,
            bool sameSense = true)
        {
            var loop = builder.AllocateLoopId(); var ids = uses.Select(_ => builder.AllocateCoedgeId()).ToArray();
            for (var k = 0; k < ids.Length; k++)
                builder.AddCoedge(new(ids[k], uses[k].Edge, loop, ids[(k + 1) % ids.Length],
                    ids[(k + ids.Length - 1) % ids.Length], uses[k].Reverse));
            builder.AddLoop(new Loop(loop, ids)); var face = builder.AddFace([loop]); faces.Add(face);
            var surfaceId = new SurfaceGeometryId(geometry.Surfaces.Count() + 1);
            geometry.AddSurface(surfaceId, surface); bindings.AddFaceBinding(new(face, surfaceId, sameSense));
            return (ids, face, surfaceId);
        }

        private VertexId AddVertex(Point3D point) { var id = builder.AddVertex(); positions.Add(id, point); return id; }
        private EdgeId Arc(VertexId start, VertexId end)
        {
            var a = positions[start] - Point3D.Origin; var b = positions[end] - Point3D.Origin;
            var major = a.Length >= b.Length ? a : b; var minor = a.Length >= b.Length ? b : a * -1;
            var angle = a.Length >= b.Length ? 0d : 1.5 * double.Pi;
            var ellipse = new Ellipse3Curve(Point3D.Origin, Direction3D.Create(Direction3D.Create(major).ToVector().Cross(Direction3D.Create(minor).ToVector())), major.Length, minor.Length, Direction3D.Create(major));
            return AddEdge(start, end, CurveGeometry.FromEllipse(ellipse), new(angle, angle + double.Pi / 2));
        }
        private EdgeId AddEdge(VertexId start, VertexId end, CurveGeometry curve, ParameterInterval domain)
        {
            var id = new CurveGeometryId(geometry.Curves.Count() + 1); geometry.AddCurve(id, curve);
            var edge = builder.AddEdge(start, end); bindings.AddEdgeBinding(new(edge, id, domain));
            return edge;
        }
    }
}
