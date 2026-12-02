using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal sealed class BrepCrownedBridgeFillet
{
    internal sealed record Supports(double Radius, double Width, double Hub, double Crown, double AxisZ,
        double Floor, double Flat, double End, double HubEnd)
    {
        internal double HubOffset => Hub + Radius;
        internal double CrownOffset => Crown + Radius;
        internal double WallOffset => Width + Radius;
        internal double FootCenter => Floor + Radius;
        internal double RoofCenter => Flat + Radius;
        internal double UprightX => Chord(HubOffset, WallOffset);
        internal double MillLineY => Chord(Crown, Flat - AxisZ);
        internal double WallTop => AxisZ + Chord(Crown, Width);
        internal double FlatHubStation => Chord(CrownOffset, RoofCenter - AxisZ);
        internal double WallCrownStation => Width * CrownOffset / Crown;
        internal double ChartFrom => double.Max(0, FlatHubStation - Radius / 2);
        internal double ChartTo => double.Min(CrownOffset, double.Min(HubOffset, WallOffset + Radius));

        internal bool IsAdmissible => Radius > 0 && Floor < WallTop && WallTop < Flat && Flat + Radius < HubEnd
            && Floor + Radius < WallTop && 0 < MillLineY && MillLineY < Width && Width < Hub && HubOffset < End
            && FlatHubStation < WallCrownStation && WallCrownStation < ChartTo;
    }

    private readonly Supports supports;
    private static readonly Direction3D X = D(new(1, 0, 0)), Y = D(new(0, 1, 0)), Z = D(new(0, 0, 1));
    private static Direction3D D(Vector3D axis) => Direction3D.Create(axis);
    private static double Chord(double r, double q) => System.Math.Sqrt((r - q) * (r + q));
    private static Point3D Mirror(Point3D p, int x, int y) => new(x * p.X, y * p.Y, p.Z);
    private static bool Near(double a, double b) => System.Math.Abs(a - b) < 1e-6;
    // The ball centers lie on the intersection of the two offset cylinders.
    private Point3D Center(double y) => new(Chord(supports.HubOffset, y), y, supports.AxisZ + Chord(supports.CrownOffset, y));
    private Point3D Roll(double y, double t)
    {
        var center = Center(y);
        var left = new Vector3D(-center.X / supports.HubOffset, -y / supports.HubOffset, 0);
        var right = new Vector3D(0, -y / supports.CrownOffset, -(center.Z - supports.AxisZ) / supports.CrownOffset);
        var angle = System.Math.Acos(left.Dot(right));
        return center + (left * System.Math.Sin((1 - t) * angle) + right * System.Math.Sin(t * angle)) * (supports.Radius / System.Math.Sin(angle));
    }

    private static double Bisect(Func<double, double> f, double a, double b)
    {
        var first = f(a);
        var last = f(b);
        if (first == 0d) return a;
        if (last == 0d) return b;
        if (!double.IsFinite(first) || !double.IsFinite(last) || first * last > 0d)
            throw new InvalidOperationException($"Unbracketed root {a:R}, {b:R}");
        for (var i = 0; i < 50; i++)
        {
            double mid = (a + b) / 2;
            if (first * f(mid) > 0) a = mid;
            else b = mid;
        }
        return (a + b) / 2;
    }

    private double WallStation(double fan) => Bisect(y => Roll(y, fan).Y - supports.Width, supports.Width - supports.Radius / 2, supports.ChartTo);
    private double FlatResidual(Point3D p) => double.Hypot(double.Hypot(p.X, p.Y) - supports.HubOffset, p.Z - supports.RoofCenter) - supports.Radius;
    private double SideResidual(Point3D p) => double.Hypot(p.X - supports.UprightX, p.Y - supports.WallOffset) - supports.Radius;
    private double TrimRoot(double fan, double lo, double hi, Func<Point3D, double> residual, Func<Point3D, bool> accept)
    {
        const int steps = 512;
        for (var i = 0; i < steps; i++)
        {
            double a = lo + (hi - lo) * i / steps, b = lo + (hi - lo) * (i + 1) / steps;
            double F(double y) => residual(Roll(y, fan));
            if (F(a) * F(b) > 0) continue;
            double y = Bisect(F, a, b);
            if (accept(Roll(y, fan))) return y;
        }
        throw new InvalidOperationException($"Missing trim at fan {fan:R} in {lo:R}..{hi:R}");
    }

    private double FlatTrim(double fan) => fan == 0 ? supports.FlatHubStation
        : TrimRoot(fan, supports.FlatHubStation - supports.Radius, supports.FlatHubStation + supports.Radius, FlatResidual,
            p => p.Z >= supports.Flat - 1e-9 && p.Z <= supports.RoofCenter + 1e-9 && double.Hypot(p.X, p.Y) <= supports.HubOffset + 1e-9);
    private double SideTrim(double fan, double @event) => fan == 0 ? supports.WallOffset : fan >= @event ? WallStation(fan)
        : TrimRoot(fan, supports.WallOffset - supports.Radius, supports.WallOffset + supports.Radius, SideResidual,
            p => p.X <= supports.UprightX + 1e-8 && supports.UprightX * (p.Y - supports.WallOffset) - supports.WallOffset * (p.X - supports.UprightX) <= 1e-8);

    private Point3D CrownOnFlatRoll(double y)
    {
        var dz = (supports.MillLineY - y) * (supports.MillLineY + y) / (Chord(supports.Crown, y) + (supports.Flat - supports.AxisZ));
        var z = supports.Flat + dz;
        var rho = supports.HubOffset - System.Math.Sqrt(dz * (2 * supports.Radius - dz));
        return new(Chord(rho, y), y, z);
    }

    private sealed record Fit(Point3D[] Controls)
    {
        internal static Fit Interpolate(int degree, Func<double, Point3D> sample)
        {
            var matrix = new double[degree + 1, degree + 1];
            var rhs = new Vector3D[degree + 1];
            var origin = new Point3D(0, 0, 0);
            for (var i = 0; i <= degree; i++)
            {
                double t = (1 - System.Math.Cos(System.Math.PI * i / degree)) / 2;
                rhs[i] = sample(t) - origin;
                double binomial = 1;
                for (var j = 0; j <= degree; j++)
                {
                    matrix[i, j] = binomial * System.Math.Pow(t, j) * System.Math.Pow(1 - t, degree - j);
                    binomial *= (degree - j) / (double)(j + 1);
                }
            }
            for (var col = 0; col <= degree; col++)
            {
                var pivot = col;
                for (var row = col + 1; row <= degree; row++)
                    if (System.Math.Abs(matrix[row, col]) > System.Math.Abs(matrix[pivot, col])) pivot = row;
                for (var j = col; j <= degree; j++) (matrix[pivot, j], matrix[col, j]) = (matrix[col, j], matrix[pivot, j]);
                (rhs[pivot], rhs[col]) = (rhs[col], rhs[pivot]);
                double diagonal = matrix[col, col];
                for (var j = col; j <= degree; j++) matrix[col, j] /= diagonal;
                rhs[col] /= diagonal;
                for (var row = 0; row <= degree; row++)
                {
                    if (row == col) continue;
                    var scale = matrix[row, col];
                    for (var j = col; j <= degree; j++) matrix[row, j] -= scale * matrix[col, j];
                    rhs[row] -= rhs[col] * scale;
                }
            }
            return new(rhs.Select(p => origin + p).ToArray());
        }
        internal BSpline3Curve Curve() => new(Controls.Length - 1, Controls, [Controls.Length, Controls.Length], [0d, 1d], "UNSPECIFIED", false, false, "UNSPECIFIED");
    }

    // Neighbor domains share a single 3D boundary. Spline curves retain a separate UV trace on each support.
    private sealed record Group(string Name, SurfaceGeometry Support, bool Aligned)
    {
        public List<EdgeId> Edges { get; } = [];
        public Dictionary<EdgeId, PcurveGeometry> Pcurves { get; } = [];

    }

    private readonly BrepBody source;
    private readonly BrepGeometryStore geometry;
    private readonly BrepBindingModel bindings;
    private readonly TopologyModel topology = new();
    private readonly Dictionary<VertexId, Point3D> points;
    private readonly Dictionary<FaceId, Group> domains = [];
    private readonly Dictionary<string, Group> groups = [];
    private readonly Dictionary<EdgeId, bool> directions = [];
    private readonly HashSet<EdgeId> transferred = [];
    private int nextVertex, nextEdge, nextCoedge, nextLoop, nextFace, nextCurve, nextSurface;

    private BrepCrownedBridgeFillet(BrepBody source, Supports supports)
    {
        this.source = source;
        this.supports = supports;
        geometry = source.Geometry.Clone();
        bindings = new();
        var t = source.Topology;
        points = t.Vertices.ToDictionary(v => v.Id, v => source.TryGetVertexPoint(v.Id, out var p) ? p : throw new InvalidOperationException("No vertex point."));
        nextVertex = t.Vertices.Max(v => v.Id.Value);
        nextEdge = t.Edges.Max(e => e.Id.Value);
        nextCoedge = t.Coedges.Max(c => c.Id.Value);
        nextLoop = t.Loops.Max(l => l.Id.Value);
        nextFace = t.Faces.Max(f => f.Id.Value);
        nextCurve = geometry.Curves.Max(c => c.Key.Value);
        nextSurface = geometry.Surfaces.Max(s => s.Key.Value);
        foreach (var v in t.Vertices) topology.AddVertex(v);
    }

    private Group Domain(string name, SurfaceGeometry support, bool aligned) =>
        groups.TryGetValue(name, out var existing) ? existing : groups[name] = new(name, support, aligned);

    private static string Key(string name, int x, int y) => name + ":" + x + ":" + y;

    private void FindDomains()
    {
        foreach (var face in source.Topology.Faces)
        {
            if (!source.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface is null) continue;
            var p = face.LoopIds.SelectMany(l => source.Topology.GetLoop(l).CoedgeIds)
                .Select(c => source.Topology.GetEdge(source.Topology.GetCoedge(c).EdgeId))
                .SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }).Distinct().Select(v => points[v]).ToArray();
            if (p.Length == 0) continue;
            var x = System.Math.Sign(p.Average(q => q.X));
            var y = System.Math.Sign(p.Average(q => q.Y));
            var high = p.Max(q => q.Z);
            string? name = null;
            if (surface.Plane is { } plane)
            {
                var n = plane.Normal.ToVector();
                if (System.Math.Abs(n.Z) > .99 && Near(plane.Origin.Z, supports.Floor)) name = Key("floor", 0, y);
                else if (System.Math.Abs(n.Z) > .99 && Near(plane.Origin.Z, supports.Flat)) name = Key("flat", x, 0);
                else if (System.Math.Abs(n.Y) > .99 && Near(System.Math.Abs(plane.Origin.Y), supports.Width)) name = Key("side", x, y);
                else if (System.Math.Abs(n.X) > .99 && Near(System.Math.Abs(plane.Origin.X), supports.End)) name = Key("end", x, 0);
            }
            else if (surface.Cylinder is { } cyl)
            {
                if (Near(cyl.Radius, supports.Crown) && Near(cyl.Origin.Z, supports.AxisZ) && System.Math.Abs(cyl.Axis.ToVector().X) > .99)
                    name = Key("crown", x, y);
                else if (Near(cyl.Radius, supports.Hub) && System.Math.Abs(cyl.Axis.ToVector().Z) > .99 && Near(cyl.Origin.X, 0) && Near(cyl.Origin.Y, 0) && high < supports.HubEnd + 1e-6)
                    name = Key("hub", x, y);
            }
            if (name is not null)
                domains.Add(face.Id, Domain(name, surface, source.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface));
        }
        if (groups.Count != 18) throw new InvalidOperationException("Unexpected supports: " + string.Join(", ", groups.Keys));
    }

    private VertexId Vertex(Point3D p)
    {
        foreach (var (id, q) in points)
            if ((p - q).Length < 1e-7) return id;
        var v = new VertexId(++nextVertex);
        points.Add(v, p);
        topology.AddVertex(new(v));
        return v;
    }

    private EdgeId Edge(Point3D from, Point3D to, CurveGeometry c, ParameterInterval range, Group left, Group right)
    {
        var id = new EdgeId(++nextEdge);
        topology.AddEdge(new(id, Vertex(from), Vertex(to)));
        var curveId = new CurveGeometryId(++nextCurve);
        geometry.AddCurve(curveId, c);
        bindings.AddEdgeBinding(new(id, curveId, range));
        left.Edges.Add(id);
        right.Edges.Add(id);
        return id;
    }

    private void Line(Point3D a, Point3D b, Group left, Group right)
    {
        var delta = b - a;
        Edge(a, b, CurveGeometry.FromLine(new(a, D(delta))), new(0, delta.Length), left, right);
    }

    private void Arc(Point3D center, Point3D a, Point3D b, Group left, Group right)
    {
        var u = a - center;
        var v = b - center;
        var n = u.Cross(v);
        var angle = System.Math.Atan2(n.Length, u.Dot(v));
        Edge(a, b, CurveGeometry.FromCircle(new(center, D(n), u.Length, D(u))), new(0, angle), left, right);
    }

    private static SurfaceParameterPoint Uv(SurfaceGeometry support, Point3D p) => support switch
    {
        { Cylinder: { } c } => Cylindrical(c.Origin, c.Axis, c.XAxis, c.YAxis, p),
        { Torus: { } t } => Toroidal(t, p),
        { Plane: { } w } => new((p - w.Origin).Dot(w.UAxis.ToVector()), (p - w.Origin).Dot(w.VAxis.ToVector())),
        _ => throw new NotSupportedException(support.Kind.ToString())
    };

    private static SurfaceParameterPoint Toroidal(TorusSurface t, Point3D p)
    {
        var uv = Cylindrical(t.Center, t.Axis, t.XAxis, t.YAxis, p);
        var delta = p - t.Center - t.Axis.ToVector() * uv.V;
        return new(uv.U, System.Math.Atan2(uv.V, delta.Length - t.MajorRadius));
    }

    private static SurfaceParameterPoint Cylindrical(Point3D orig, Direction3D axis, Direction3D x, Direction3D y, Point3D p)
    {
        var d = p - orig;
        return new(System.Math.Atan2(d.Dot(y.ToVector()), d.Dot(x.ToVector())), d.Dot(axis.ToVector()));
    }

    private void Fitted(Func<double, Point3D> sample, Group left, Group right, Func<double, Point3D>? chart = null)
    {
        var curve = Fit.Interpolate(10, sample).Curve();
        var range = new ParameterInterval(0, 1);
        var id = Edge(sample(0), sample(1), CurveGeometry.FromBSpline(curve), range, left, right);
        foreach (var group in new[] { left, right })
        {
            if (group.Support.BSplineSurfaceWithKnots is not null)
            {
                group.Pcurves[id] = PcurveGeometry.Polynomial(range, Fit.Interpolate(10, chart!).Curve());
                continue;
            }
            var baseUv = Uv(group.Support, curve.Evaluate(0));
            Point3D Project(double t)
            {
                var uv = Uv(group.Support, curve.Evaluate(t));
                var u = group.Support.Plane is not null ? uv.U : baseUv.U + System.Math.IEEERemainder(uv.U - baseUv.U, 2 * System.Math.PI);
                var v = group.Support.Torus is null ? uv.V : baseUv.V + System.Math.IEEERemainder(uv.V - baseUv.V, 2 * System.Math.PI);
                return new(u, v, 0);
            }
            group.Pcurves[id] = PcurveGeometry.Polynomial(range, Fit.Interpolate(10, Project).Curve());
        }
    }

    private void Trace()
    {
        const int du = 9, dv = 12;
        // The trim leaves the upright round at its tangency with the bridge wall.
        var wallTransition = Bisect(f => Roll(WallStation(f), f).X - supports.UprightX, 0, 1);
        var flatCrownStation = FlatTrim(1);
        var sideHub = Roll(supports.WallOffset, 0);
        var sideWall = Roll(WallStation(wallTransition), wallTransition);
        var sideCrown = Roll(supports.WallCrownStation, 1);
        var flatHub = Roll(supports.FlatHubStation, 0);
        var flatCrown = Roll(flatCrownStation, 1);
        var millToe = new Point3D(Chord(supports.HubOffset, supports.MillLineY), supports.MillLineY, supports.Flat);
        var poles = new IReadOnlyList<Point3D>[du + 1];
        var intermediate = Enumerable.Range(0, dv + 1).Select(v =>
        {
            var fan = (1 - System.Math.Cos(System.Math.PI * v / dv)) / 2;
            return Fit.Interpolate(du, u => Roll(supports.ChartFrom + (supports.ChartTo - supports.ChartFrom) * u, fan)).Controls;
        }).ToArray();
        for (var u = 0; u <= du; u++)
        {
            var at = u;
            poles[u] = Fit.Interpolate(dv, v => intermediate[(int)System.Math.Round(System.Math.Acos(1 - 2 * v) * dv / System.Math.PI)][at]).Controls;
        }
        Group G(string name, int i, int j) => groups[Key(name, i, j)];
        foreach (var y in new[] { -1, 1 })
        {
            var floor = G("floor", 0, y);
            var torus = Domain(Key("lowerTorus", 0, y), SurfaceGeometry.FromTorus(new(new(0, 0, supports.FootCenter), Z, supports.HubOffset, supports.Radius, X)), false);
            Arc(new(0, 0, supports.Floor), new(supports.UprightX, y * supports.WallOffset, supports.Floor), new(-supports.UprightX, y * supports.WallOffset, supports.Floor), floor, torus);
            foreach (var x in new[] { -1, 1 })
            {
                var hub = G("hub", x, y);
                var sphereCenter = Mirror(new(supports.UprightX, supports.WallOffset, supports.FootCenter), x, y);
                var floorContact = Mirror(new(supports.UprightX, supports.WallOffset, supports.Floor), x, y);
                var wallContact = Mirror(new(supports.UprightX, supports.Width, supports.FootCenter), x, y);
                var hubContact = Mirror(new(supports.Hub * supports.UprightX / supports.HubOffset,
                    supports.Hub * supports.WallOffset / supports.HubOffset, supports.FootCenter), x, y);
                var hubSeamFoot = Mirror(new(0, supports.Hub, supports.FootCenter), x, y);
                var hubSeamTop = Mirror(new(0, supports.Hub, supports.HubEnd), x, y);
                var side = G("side", x, y);
                var wall = G("end", x, 0);
                var crown = G("crown", x, y);
                var flat = G("flat", x, 0);
                var upright = Domain(Key("upright", x, y), SurfaceGeometry.FromCylinder(new(sphereCenter, Z, supports.Radius, X)), false);
                var foot = Domain(Key("foot", x, y), SurfaceGeometry.FromCylinder(new(new(0, y * supports.WallOffset, supports.FootCenter), X, supports.Radius, Y)), false);
                // The three great circles are two meridians and the equator in this frame.
                var sphere = Domain(Key("sphere", x, y), SurfaceGeometry.FromSphere(new(sphereCenter, Z, supports.Radius, X)), false);
                var upper = Domain(Key("upperTorus", x, 0), SurfaceGeometry.FromTorus(new(new(0, 0, supports.RoofCenter), Z, supports.HubOffset, supports.Radius, X)), false);
                var surface = new BSplineSurfaceWithKnots(du, dv, poles.Select(row => (IReadOnlyList<Point3D>)row.Select(p => Mirror(p, x, y)).ToArray()).ToArray(),
                    "UNSPECIFIED", false, false, false, [du + 1, du + 1], [dv + 1, dv + 1], [0d, 1d], [0d, 1d], "UNSPECIFIED");
                var centerStation = (supports.FlatHubStation + supports.WallOffset) / 2;
                var step = (supports.WallOffset - supports.FlatHubStation) * 1e-4;
                var along = Roll(centerStation + step, 0.5) - Roll(centerStation - step, 0.5);
                var across = Roll(centerStation, 0.5001) - Roll(centerStation, 0.4999);
                var facing = along.Cross(across).Dot(Center(centerStation) - Roll(centerStation, 0.5));
                var canal = Domain(Key("canal", x, y), SurfaceGeometry.FromBSplineSurfaceWithKnots(surface), facing * x * y > 0);
                Point3D M(Point3D p) => Mirror(p, x, y);

                Arc(sphereCenter, floorContact, wallContact, foot, sphere);
                Arc(sphereCenter, wallContact, hubContact, upright, sphere);
                Arc(sphereCenter, hubContact, floorContact, torus, sphere);
                Arc(new(0, 0, supports.FootCenter), hubContact, hubSeamFoot, hub, torus);
                if (x > 0) Line(hubSeamFoot, hubSeamTop, hub, G("hub", -x, y));
                if (y > 0) Line(new(x * supports.Hub, 0, supports.RoofCenter), new(x * supports.Hub, 0, supports.HubEnd), hub, G("hub", x, -y));

                var endFloor = M(new(supports.End, supports.WallOffset, supports.Floor));
                var endSide = M(new(supports.End, supports.Width, supports.FootCenter));
                var endTop = M(new(supports.End, supports.Width, supports.WallTop));
                var outside = FloorTip(floor, x);
                Line(floorContact, endFloor, floor, foot);
                Line(outside, endFloor, floor, wall);
                Arc(M(new(supports.End, supports.WallOffset, supports.FootCenter)), endFloor, endSide, foot, wall);
                Line(wallContact, endSide, side, foot);
                Line(endSide, endTop, side, wall);
                Line(M(sideCrown), endTop, crown, side);
                Line(wallContact, M(sideWall), side, upright);
                Line(hubContact, M(sideHub), hub, upright);

                var top = M(new(supports.End, supports.MillLineY, supports.Flat));
                Line(M(millToe), top, flat, crown);
                Fitted(t => M(CrownOnFlatRoll(millToe.Y + (flatCrown.Y - millToe.Y) * t * t)), crown, upper);
                if (y > 0)
                {
                    Arc(new(0, 0, supports.Flat), M(millToe), Mirror(millToe, x, -1), flat, upper);
                }
                Arc(new(0, 0, supports.RoofCenter), M(flatHub), new(x * supports.Hub, 0, supports.RoofCenter), upper, hub);

                void TraceEdge(Func<double, (double Y, double T)> station, Group neighbor)
                {
                    Fitted(s => { var (a, b) = station(s); return M(Roll(a, b)); }, canal, neighbor,
                        s => { var (a, b) = station(s); return new((a - supports.ChartFrom) / (supports.ChartTo - supports.ChartFrom), b, 0); });
                }
                TraceEdge(s => (supports.FlatHubStation + (supports.WallOffset - supports.FlatHubStation) * s, 0), hub);
                TraceEdge(s => (flatCrownStation + (supports.WallCrownStation - flatCrownStation) * s, 1), crown);
                TraceEdge(s => (FlatTrim(s), s), upper);
                TraceEdge(s => { var t = s * wallTransition; return (SideTrim(t, wallTransition), t); }, upright);
                TraceEdge(s => { var t = wallTransition + (1 - wallTransition) * s; return (WallStation(t), t); }, side);
            }
        }
    }


    private Point3D FloorTip(Group floor, int x) => floor.Edges.Where(transferred.Contains)
        .SelectMany(e => { var edge = topology.GetEdge(e); return new[] { points[edge.StartVertexId], points[edge.EndVertexId] }; })
        .First(p => Near(p.X, x * supports.End) && System.Math.Abs(p.Y) > supports.WallOffset);

    private void CopyEdge(EdgeId id)
    {
        if (!transferred.Add(id)) return;
        topology.AddEdge(source.Topology.GetEdge(id));
        bindings.AddEdgeBinding(source.Bindings.GetEdgeBinding(id));
    }

    // Retain all cuts and other boundaries owned by faces outside the junction.
    private void CopyBoundary()
    {
        var t = source.Topology;
        var normalized = StepLoopOrientation.ReversedLoops(source, t.Loops.Where(loop => loop.Kind == LoopKind.Edge)
            .ToDictionary(loop => loop.Id, loop => (IReadOnlyList<(Coedge, bool)>)loop.CoedgeIds.Select(id =>
            {
                var use = t.GetCoedge(id);
                return (use, use.IsReversed);
            }).ToArray()));
        var edgeUses = t.Faces.SelectMany(f => f.LoopIds.SelectMany(l => t.GetLoop(l).CoedgeIds)
            .Select(use => (Face: f.Id, Use: t.GetCoedge(use)))).ToLookup(item => item.Use.EdgeId);
        foreach (var f in t.Faces.Where(f => !domains.ContainsKey(f.Id)))
        {
            topology.AddFace(f);
            bindings.AddFaceBinding(source.Bindings.GetFaceBinding(f.Id));
            foreach (var l in f.LoopIds)
            {
                var loop = t.GetLoop(l);
                topology.AddLoop(loop);
                if (source.Bindings.TryGetFaceBoundaryRoleBinding(l, out var role)) bindings.AddFaceBoundaryRoleBinding(role);
                if (source.Bindings.TryGetVertexLoopParameterBinding(l, out var location)) bindings.AddVertexLoopParameterBinding(location);
                foreach (var id in loop.CoedgeIds)
                {
                    var c = t.GetCoedge(id);
                    CopyEdge(c.EdgeId);
                    topology.AddCoedge(c);
                    if (source.Bindings.TryGetPcurveBinding(id, out var pcurve)) bindings.AddPcurveBinding(pcurve);
                    directions[c.EdgeId] = !(c.IsReversed ^ normalized.Contains(l));
                }
            }
        }
        foreach (var items in edgeUses)
        {
            var faces = items.Select(i => domains.GetValueOrDefault(i.Face)).ToArray();
            if (faces.Length != 2 || (faces[0] is null && faces[1] is null) || faces[0] == faces[1]) continue;
            if (faces[0] is { } a && faces[1] is { } b)
            {
                var pair = new[] { a.Name.Split(':')[0], b.Name.Split(':')[0] };
                if (!(pair.Contains("end") && (pair.Contains("crown") || pair.Contains("flat")))) continue;
            }
            CopyEdge(items.Key);
            foreach (var group in faces.OfType<Group>()) group.Edges.Add(items.Key);
        }
    }

    private sealed record Boundary(Group Group, (EdgeId Edge, bool Reverse)[] Traversal)
    {
        public bool? Flip { get; set; }
    }

    private IEnumerable<Boundary> Cycles(Group group)
    {
        var pending = group.Edges.ToHashSet();
        var degree = group.Edges.SelectMany(e => { var edge = topology.GetEdge(e); return new[] { edge.StartVertexId, edge.EndVertexId }; }).GroupBy(v => v);
        var odd = degree.Where(g => g.Count() != 2).ToArray();
        if (odd.Length > 0) throw new InvalidOperationException(group.Name + " open or branching at " + string.Join("; ", odd.Select(g => $"{points[g.Key]} degree {g.Count()}")));
        while (pending.Count > 0)
        {
            var id = pending.First(); pending.Remove(id);
            var edge = topology.GetEdge(id);
            var traversal = new List<(EdgeId, bool)> { (id, false) };
            var at = edge.EndVertexId;
            while (at != edge.StartVertexId)
            {
                var next = pending.Single(candidate => { var next = topology.GetEdge(candidate); return next.StartVertexId == at || next.EndVertexId == at; });
                pending.Remove(next);
                var n = topology.GetEdge(next);
                bool flip = n.EndVertexId == at;
                traversal.Add((next, flip));
                at = flip ? n.StartVertexId : n.EndVertexId;
            }
            yield return new(group, traversal.ToArray());
        }
    }

    private FaceId AddGroup(Group g, Boundary[] boundaries)
    {
        var face = new FaceId(++nextFace);
        var surf = new SurfaceGeometryId(++nextSurface);
        geometry.AddSurface(surf, g.Support);
        bindings.AddFaceBinding(new(face, surf, g.Aligned));
        double Length(Boundary b) => b.Traversal.Sum(e =>
        {
            var edge = topology.GetEdge(e.Edge);
            return (points[edge.StartVertexId] - points[edge.EndVertexId]).Length;
        });
        var loops = new List<LoopId>();
        foreach (var boundary in boundaries.OrderByDescending(Length))
        {
            var id = new LoopId(++nextLoop);
            var ids = boundary.Traversal.Select(_ => new CoedgeId(++nextCoedge)).ToArray();
            var traversal = boundary.Flip == true
                ? boundary.Traversal.Reverse().Select(e => (e.Edge, Reverse: !e.Reverse)).ToArray() : boundary.Traversal;
            for (var i = 0; i < ids.Length; i++)
            {
                var use = traversal[i];
                topology.AddCoedge(new(ids[i], use.Edge, id, ids[(i + 1) % ids.Length], ids[(i + ids.Length - 1) % ids.Length], use.Reverse));
                if (g.Pcurves.TryGetValue(use.Edge, out var pcurve)) bindings.AddPcurveBinding(new(ids[i], face, surf, pcurve));
            }
            bindings.AddFaceBoundaryRoleBinding(new(face, id, loops.Count == 0 ? FaceBoundaryRole.Outer : FaceBoundaryRole.Inner));
            topology.AddLoop(new(id, ids));
            loops.Add(id);
        }
        topology.AddFace(new(face, loops));
        return face;
    }

    internal static (BrepBody? Body, string? Error) Apply(BrepBody source, Supports supports)
    {
        if (!supports.IsAdmissible || source.Topology.Shells.Count() != 1)
            return (null, "a crowned bridge fillet needs a single centered stack and enough clearance for the common radius.");

        try
        {
            var result = new BrepCrownedBridgeFillet(source, supports).Build();
            var evidence = BrepPcurveValidator.Validate(result);
            return evidence.IsValid ? (result, null) : (null, string.Join("; ", evidence.Diagnostics.Take(4)));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            return (null, $"the crowned bridge fillet could not form a closed patch network ({exception.Message}).");
        }
    }

    private BrepBody Build()
    {
        FindDomains();
        CopyBoundary();
        Trace();
        var all = groups.Values.SelectMany(Cycles).ToArray();
        var pending = all.ToHashSet();
        while (pending.Count > 0)
        {
            var count = pending.Count;
            foreach (var boundary in all.Where(pending.Contains))
            {
                var flips = boundary.Traversal.Where(use => directions.ContainsKey(use.Edge)).Select(use => directions[use.Edge] ^ use.Reverse).Distinct().ToArray();
                if (flips.Length == 0) continue;
                if (flips.Length > 1) throw new InvalidOperationException("Orientation conflict in " + boundary.Group.Name);
                pending.Remove(boundary);
                boundary.Flip = flips[0];
                foreach (var use in boundary.Traversal)
                    if (!directions.ContainsKey(use.Edge)) directions.Add(use.Edge, !(use.Reverse ^ flips[0]));
            }
            if (count == pending.Count) throw new InvalidOperationException("Unoriented group: " + string.Join(", ", pending.Select(p => p.Group.Name)));
        }
        var newFaces = all.GroupBy(b => b.Group).Select(g => AddGroup(g.Key, g.ToArray())).ToArray();
        foreach (var s in source.Topology.Shells)
            topology.AddShell(s with { FaceIds = [.. s.FaceIds.Where(f => !domains.ContainsKey(f)), .. newFaces] });
        foreach (var b in source.Topology.Bodies) topology.AddBody(b);
        var body = new BrepBody(topology, geometry, bindings, points, shellRepresentation: source.ShellRepresentation);
        return body;
    }
}







