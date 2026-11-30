using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundarySphere(Point3D Center, double Radius);
internal readonly record struct BoundaryBox(Point3D Min, Point3D Max)
{
    public static bool IsValid(Point3D min, Point3D max)
    {
        var size = max - min;
        var tolerance = BoundaryComposePlanner.LinearTolerance;
        return double.IsFinite(size.Length) && size.X > tolerance && size.Y > tolerance && size.Z > tolerance;
    }
}

internal enum BoundaryKeep { Whole, Inside, Outside, Below }

internal sealed record BoundaryFaceRequest(string Name, string Trace, string? Trim, BoundaryKeep Keep, string? Operand, bool Reverse);

internal sealed record BoundaryComposeFace(string Name, string Trace, SurfaceGeometry Support,
    IReadOnlyList<Point3D> Perimeter, bool? RimReversed = null, bool ReverseSurface = false);

internal sealed record BoundaryComposePlan(string Name, string RimName, Circle3Curve Rim,
    IReadOnlyList<BoundaryComposeFace> Faces, string? PocketName = null);

internal static class BoundaryComposePlanner
{
    internal const double LinearTolerance = 1e-7;
    private static readonly Direction3D Up = Direction3D.Create(new Vector3D(0, 0, 1));
    private static readonly Direction3D XAxis = Direction3D.Create(new Vector3D(1, 0, 0));
    private static readonly Direction3D YAxis = Direction3D.Create(new Vector3D(0, 1, 0));
    private static readonly (string Name, int[] Corners)[] BoxSides =
    [
        ("Bottom", [3, 2, 1, 0]), ("Left", [3, 0, 4, 7]), ("Right", [1, 2, 6, 5]),
        ("Front", [0, 1, 5, 4]), ("Back", [2, 3, 7, 6]), ("Top", [4, 5, 6, 7]),
    ];

    internal static KernelResult<BoundaryComposePlan> Plan(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string rimName, string first, string second, IReadOnlyDictionary<string, BoundarySphere> spheres,
        IReadOnlyDictionary<string, BoundaryBox> boxes)
    {
        if (spheres.TryGetValue(first, out var a) && spheres.TryGetValue(second, out var b))
            return PlanSpheres(name, faces, rimName, first, a, second, b);
        if (TryTop(first, boxes, out var box) && spheres.TryGetValue(second, out var sphere))
            return PlanPocket(name, faces, rimName, first[..^4], box, second, sphere);
        if (TryTop(second, boxes, out box) && spheres.TryGetValue(first, out sphere))
            return PlanPocket(name, faces, rimName, second[..^4], box, first, sphere);
        return Fail("intersection-invalid", "The rim must come from two spheres or a Box.Top plane and a sphere.");
    }

    private static bool TryTop(string trace, IReadOnlyDictionary<string, BoundaryBox> boxes, out BoundaryBox box)
    {
        box = default;
        return trace.EndsWith(".Top", StringComparison.Ordinal) && boxes.TryGetValue(trace[..^4], out box);
    }

    private static KernelResult<BoundaryComposePlan> PlanSpheres(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string rimName, string firstName, BoundarySphere first, string secondName, BoundarySphere second)
    {
        var separation = second.Center - first.Center;
        var distance = separation.Length;
        if (!double.IsFinite(distance) || distance <= double.Abs(first.Radius - second.Radius) + LinearTolerance
            || distance >= first.Radius + second.Radius - LinearTolerance)
            return Fail("intersection-invalid", "Two spheres must meet transversely in one circle. Tangency, containment and disjoint supports are outside this construction.");

        var axis = Direction3D.Create(separation);
        var offset = 0.5d * (distance + (first.Radius - second.Radius) / distance * (first.Radius + second.Radius));
        var radius = CircleRadius(first.Radius, offset);
        if (!double.IsFinite(radius) || radius <= LinearTolerance)
            return Fail("intersection-invalid", "The sphere intersection has no positive-radius rim.");
        var reference = double.Abs(axis.ToVector().Dot(XAxis.ToVector())) > 0.8d ? YAxis : XAxis;
        var rim = new Circle3Curve(first.Center + axis.ToVector() * offset, axis, radius, reference);
        if (faces.Count != 2 || faces.Any(face => face.Trim != rimName || face.Reverse)
            || faces[0].Keep is not (BoundaryKeep.Inside or BoundaryKeep.Outside) || faces[0].Keep != faces[1].Keep)
            return Fail("sphere-faces-invalid", "Trace two outward sphere faces with the same rim. Use Inside on both or Outside on both.");
        var firstFace = faces.FirstOrDefault(face => face.Trace == firstName && face.Operand == secondName);
        var secondFace = faces.FirstOrDefault(face => face.Trace == secondName && face.Operand == firstName);
        if (firstFace is null || secondFace is null)
            return Fail("sphere-faces-invalid", "Trace each intersecting sphere once, with the other sphere as its keep operand.");

        var inside = firstFace.Keep == BoundaryKeep.Inside;
        return KernelResult<BoundaryComposePlan>.Success(new(name, rimName, rim,
            [SphericalFace(firstFace, first, rim, inside), SphericalFace(secondFace, second, rim, !inside)]));
    }

    internal static KernelResult<BoundaryComposePlan> PlanSphericalPocket(string stock, BoundaryBox box, string pocket,
        double x, double y, double radius, double depth)
    {
        if (!double.IsFinite(radius) || !double.IsFinite(depth) || radius <= LinearTolerance || depth <= LinearTolerance
            || depth - radius >= radius - LinearTolerance)
            return Fail("pocket-dimensions", "Use a positive sphere radius and a depth strictly between zero and the sphere diameter.");

        var sphere = new BoundarySphere(new(x, y, box.Max.Z + (radius - depth)), radius);
        var rimName = pocket + ".Rim";
        var sphereName = pocket + ".Sphere";
        var faces = BoxSides.Select(side => side.Name == "Top"
            ? new BoundaryFaceRequest(side.Name, stock + ".Top", rimName, BoundaryKeep.Outside, sphereName, false)
            : new BoundaryFaceRequest(side.Name, stock + "." + side.Name, null, BoundaryKeep.Whole, null, false)).ToList();
        faces.Add(new(pocket + ".Bowl", sphereName, rimName, BoundaryKeep.Below, stock + ".Top", true));
        var plan = PlanPocket(stock, faces, rimName, stock, box, sphereName, sphere);
        return plan.IsSuccess ? KernelResult<BoundaryComposePlan>.Success(plan.Value with { PocketName = pocket }) : plan;
    }

    private static KernelResult<BoundaryComposePlan> PlanPocket(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string rimName, string boxName, BoundaryBox box, string sphereName, BoundarySphere sphere)
    {
        var min = box.Min;
        var max = box.Max;
        var height = max.Z - sphere.Center.Z;
        var radius = CircleRadius(sphere.Radius, height);
        if (double.Abs(height) >= sphere.Radius - LinearTolerance || !double.IsFinite(radius) || radius <= LinearTolerance)
            return Fail("intersection-invalid", "The sphere must cross the stock top plane in one positive-radius circle.");
        var footprint = height < 0d ? radius : sphere.Radius;
        if (sphere.Center.Z - sphere.Radius <= min.Z + LinearTolerance
            || sphere.Center.X - footprint <= min.X + LinearTolerance || sphere.Center.X + footprint >= max.X - LinearTolerance
            || sphere.Center.Y - footprint <= min.Y + LinearTolerance || sphere.Center.Y + footprint >= max.Y - LinearTolerance)
            return Fail("pocket-breakout", "The spherical cavity must clear the bottom and side faces of the stock.");

        var rim = new Circle3Curve(new(sphere.Center.X, sphere.Center.Y, max.Z), Up, radius, XAxis);
        var topTrace = boxName + ".Top";
        var top = faces.FirstOrDefault(face => face.Trace == topTrace && face.Trim == rimName
            && face.Keep == BoundaryKeep.Outside && face.Operand == sphereName && !face.Reverse);
        var bowl = faces.FirstOrDefault(face => face.Trace == sphereName && face.Trim == rimName
            && face.Keep == BoundaryKeep.Below && face.Operand == topTrace && face.Reverse);
        if (faces.Count != 7 || top is null || bowl is null)
            return Fail("pocket-faces-invalid", "Trace the six box faces and a reversed spherical bowl. Trim the top Outside the sphere and the bowl Below the top.");

        var corners = new Point3D[]
        {
            min, new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), max, new(min.X, max.Y, max.Z),
        };
        var patches = new List<BoundaryComposeFace>();
        foreach (var (side, indices) in BoxSides)
        {
            var trace = boxName + "." + side;
            var face = side == "Top" ? top : faces.FirstOrDefault(candidate => candidate.Trace == trace
                && candidate.Trim is null && candidate.Keep == BoundaryKeep.Whole && !candidate.Reverse);
            if (face is null)
                return Fail("pocket-faces-invalid", $"Trace the whole stock face '{trace}' once.");
            var perimeter = indices.Select(index => corners[index]).ToArray();
            var direction = perimeter[1] - perimeter[0];
            var normal = Direction3D.Create(direction.Cross(perimeter[2] - perimeter[0]));
            var support = SurfaceGeometry.FromPlane(new PlaneSurface(perimeter[0], normal, Direction3D.Create(direction)));
            patches.Add(new(face.Name, trace, support, perimeter, RimReversed: side == "Top" ? true : null));
        }
        patches.Add(SphericalFace(bowl, sphere, rim, positiveSide: false));
        return KernelResult<BoundaryComposePlan>.Success(new(name, rimName, rim, patches));
    }

    private static BoundaryComposeFace SphericalFace(BoundaryFaceRequest face, BoundarySphere sphere, Circle3Curve rim, bool positiveSide)
    {
        // Choosing the pole on the retained side makes the trim a latitude whose
        // increasing-U direction has the retained region on its left.
        var axis = positiveSide ? rim.Normal : Direction3D.Create(-rim.Normal.ToVector());
        var support = SurfaceGeometry.FromSphere(new SphereSurface(sphere.Center, axis, sphere.Radius, rim.XAxis));
        return new(face.Name, face.Trace, support, [], RimReversed: positiveSide == face.Reverse, ReverseSurface: face.Reverse);
    }

    private static double CircleRadius(double radius, double offset)
    {
        offset = double.Abs(offset);
        return double.Sqrt(radius - offset) * double.Sqrt(radius + offset);
    }

    private static KernelResult<BoundaryComposePlan> Fail(string code, string message) =>
        KernelResult<BoundaryComposePlan>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, code)]);
}

internal static class BoundaryComposeMaterializer
{
    internal static KernelResult<(BrepBody Body, SemanticTopologyCorrespondence Correspondence)> Build(BoundaryComposePlan plan)
    {
        var topology = new TopologyBuilder();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var vertices = new Dictionary<Point3D, VertexId>();
        var edges = new Dictionary<(VertexId Start, VertexId End), EdgeId>();
        var faces = new List<FaceId>();
        var descendants = new List<SemanticTopologyDescendant>();
        var start = VertexAt(plan.Rim.Evaluate(0d));
        var rim = topology.AddEdge(start, start);
        Bind(rim, CurveGeometry.FromCircle(plan.Rim), double.Tau);
        descendants.Add(new(plan.RimName, "Edge", SemanticTopologyRole.Unknown, plan.RimName, Edge: rim));

        foreach (var patch in plan.Faces)
        {
            var loops = new List<LoopId>();
            if (patch.Perimeter.Count > 0)
            {
                var perimeter = patch.Perimeter;
                loops.Add(Loop(Enumerable.Range(0, perimeter.Count)
                    .Select(index => Line(perimeter[index], perimeter[(index + 1) % perimeter.Count])).ToArray()));
            }
            if (patch.RimReversed is { } reversed) loops.Add(Loop([(rim, reversed)]));
            var face = topology.AddFace(loops);
            var surface = new SurfaceGeometryId(face.Value);
            geometry.AddSurface(surface, patch.Support);
            bindings.AddFaceBinding(new(face, surface, IsAlignedWithSurface: !patch.ReverseSurface));
            faces.Add(face);
            descendants.Add(new(patch.Name, "Face", SemanticTopologyRole.Unknown, patch.Trace,
                Face: face, ParentStableId: plan.Name));
        }
        topology.AddBody([topology.AddShell(faces)]);
        var body = new BrepBody(topology.Model, geometry, bindings, vertices.ToDictionary(pair => pair.Value, pair => pair.Key));
        var validation = BrepBindingValidator.Validate(body, requireAllEdgeAndFaceBindings: true);
        if (!validation.IsSuccess) return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(validation.Diagnostics);
        if (topology.Model.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2
            || uses.Count(use => use.IsReversed) != 1))
            return Fail("boundary-compose-shell-open: The shell requires two oppositely oriented uses of every edge.");
        var pcurves = BrepPcurveRecovery.Populate(topology.Model, geometry, bindings);
        if (!pcurves.IsSuccess)
            return Fail(string.Join("; ", pcurves.Diagnostics.Select(item => item.Code + ": " + item.Message)));
        return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Success((body,
            new(plan.Name, descendants, [plan.PocketName is null ? "Concept Struct" : "Pocket<Spherical>", "BoundaryCompose", "SharedRim"])));

        VertexId VertexAt(Point3D point)
        {
            if (!vertices.TryGetValue(point, out var vertex)) vertices.Add(point, vertex = topology.AddVertex());
            return vertex;
        }
        void Bind(EdgeId edge, CurveGeometry curve, double length)
        {
            var id = new CurveGeometryId(edge.Value);
            geometry.AddCurve(id, curve);
            bindings.AddEdgeBinding(new(edge, id, new ParameterInterval(0d, length)));
        }
        (EdgeId Edge, bool Reversed) Line(Point3D a, Point3D b)
        {
            var from = VertexAt(a);
            var to = VertexAt(b);
            if (edges.TryGetValue((from, to), out var forward)) return (forward, false);
            if (edges.TryGetValue((to, from), out var reverse)) return (reverse, true);
            var edge = topology.AddEdge(from, to);
            edges.Add((from, to), edge);
            var delta = b - a;
            Bind(edge, CurveGeometry.FromLine(new Line3Curve(a, Direction3D.Create(delta))), delta.Length);
            return (edge, false);
        }
        LoopId Loop(IReadOnlyList<(EdgeId Edge, bool Reversed)> uses)
        {
            var id = topology.AllocateLoopId();
            var coedges = uses.Select(_ => topology.AllocateCoedgeId()).ToArray();
            for (var i = 0; i < coedges.Length; i++)
                topology.AddCoedge(new(coedges[i], uses[i].Edge, id, coedges[(i + 1) % coedges.Length],
                    coedges[(i + coedges.Length - 1) % coedges.Length], uses[i].Reversed));
            topology.AddLoop(new Loop(id, coedges));
            return id;
        }
    }

    private static KernelResult<(BrepBody, SemanticTopologyCorrespondence)> Fail(string message) =>
        KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(
            [new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, "FirmamentV2.BoundaryCompose")]);
}
