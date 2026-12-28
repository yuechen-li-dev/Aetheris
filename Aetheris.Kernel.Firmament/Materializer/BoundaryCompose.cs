using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundarySphere(Point3D Center, double Radius);
internal readonly record struct BoundaryPlane(Point3D Origin, Direction3D Normal);
internal readonly record struct BoundaryCylinder(Point3D Origin, Direction3D Axis, double Radius, double From, double To)
{
    public bool IsFinite => double.IsFinite(From) && double.IsFinite(To);
}
internal readonly record struct BoundaryBox(Point3D Min, Point3D Max)
{
    public static bool IsValid(Point3D min, Point3D max)
    {
        var size = max - min;
        var tolerance = BoundaryComposePlanner.LinearTolerance;
        return double.IsFinite(size.Length) && size.X > tolerance && size.Y > tolerance && size.Z > tolerance;
    }
}

internal enum BoundaryKeep { Whole, Inside, Outside, Below, Above }

internal sealed record BoundaryFaceRequest(string Name, string Trace, string? Trim, BoundaryKeep Keep, string? Operand, bool Reverse);
internal sealed record BoundaryBoreChamfer(string Name, double Radial, double Axial);

internal sealed record BoundaryEdge(string? Name, CurveGeometry Curve, ParameterInterval Interval, Point3D Start, Point3D End)
{
    public static BoundaryEdge Circle(string? name, Circle3Curve circle)
    {
        var start = circle.Evaluate(0d);
        return new(name, CurveGeometry.FromCircle(circle), new(0d, double.Tau), start, start);
    }

    public BoundaryUse Forward => new(this, false);
    public BoundaryUse Backward => new(this, true);
}

internal readonly record struct BoundaryUse(BoundaryEdge Edge, bool Reversed, PcurveGeometry? Pcurve = null);

internal sealed record BoundaryComposeFace(string Name, string Trace, SurfaceGeometry Support,
    IReadOnlyList<Point3D> Perimeter, IReadOnlyList<BoundaryUse>? Trim = null, bool ReverseSurface = false,
    string? AuthoredName = null, IReadOnlyList<BoundaryUse>? SecondTrim = null, bool SecondTrimIsHole = false)
{
    public IReadOnlyList<BoundaryUse[]> InnerTrims { get; init; } = [];
}

internal sealed record BoundaryComposePlan(string Name, IReadOnlyList<BoundaryComposeFace> Faces, string? PocketName = null, bool Pinched = false)
{
    public string? RimFinish { get; init; }
    public IReadOnlyList<(string Kind, string Name)>? PathFinishes { get; init; }
    public BoundaryMeridianPlan? Meridian { get; init; }
    public BoundaryRoundBoxBore? RoundBoxBore { get; init; }
    public (string Guide, BoundaryBox Box, double Shift)? ParallelBox { get; init; }
    public (string Guide, BSpline3Curve Meridian, BoundaryBox? Box, double Shift)? ParallelSpheroid { get; init; }
    public int VoidFaceCount { get; init; }
    /// <summary>The faces may make several shells, in any order. The one that holds the others is the outside.</summary>
    public bool FindShells { get; init; }
    /// <summary>The faces of each void, at the end of the list.</summary>
    public IReadOnlyList<int> VoidShells { get; init; } = [];
    public (string Name, BoundaryComposePlan Stock)? PlaneCut { get; init; }
}

internal sealed record BoundaryRoundBoxBore(string Stock, string Bore, BoundaryBox Core, double Radius,
    BoundaryTorus Lip, BoundaryPlane? Floor);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanSpheroidOffset(string name, string guide,
        double a, double c, double shift, BoundaryBox? box)
    {
        // Material growth shrinks a void. Restrict the parallel to regular offsets
        // and the cavity to supports strictly inside the box before and after.
        var inward = box.HasValue ? shift : -shift;
        var small = double.Min(a, c);
        if (small <= LinearTolerance || inward >= small * small / double.Max(a, c) - LinearTolerance)
            return Fail("offset-singular", "An inward spheroid offset must stay below its least radius of curvature.");
        if (box is { } stock)
        {
            var clearance = LinearTolerance + 2 * double.Max(0, -shift);
            if (double.Min(-stock.Min.X, stock.Max.X) <= a + clearance || double.Min(-stock.Min.Y, stock.Max.Y) <= a + clearance
                || double.Min(-stock.Min.Z, stock.Max.Z) <= c + clearance)
                return Fail("offset-breakout", "The shifted spheroidal cavity must remain strictly inside the stock.");
        }
        if (MeridianHollow.SpheroidInset(a, c, inward) is not { } curve)
            return Fail("offset-fit", "The spheroidal meridian exceeded its polynomial fit budget.");
        return KernelResult<BoundaryComposePlan>.Success(new(name, []) { ParallelSpheroid = (guide, curve, box, shift) });
    }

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
        IReadOnlyDictionary<string, BoundaryBox> boxes, IReadOnlyDictionary<string, BoundaryPlane> planes,
        IReadOnlyDictionary<string, BoundaryCylinder> cylinders, bool curveSet)
    {
        if (!curveSet)
        {
            if (planes.TryGetValue(first, out var diskPlane) && spheres.TryGetValue(second, out var ball))
                return PlanSphericalCap(name, faces, rimName, first, diskPlane, second, ball);
            if (planes.TryGetValue(second, out diskPlane) && spheres.TryGetValue(first, out ball))
                return PlanSphericalCap(name, faces, rimName, second, diskPlane, first, ball);
        }
        if (curveSet)
            return PlanCurveSet(name, faces, rimName, first, second, spheres, cylinders);
        if (spheres.TryGetValue(first, out var a) && spheres.TryGetValue(second, out var b))
            return PlanSpheres(name, faces, rimName, first, a, second, b);
        if (TryTop(first, boxes, out var box) && spheres.TryGetValue(second, out var sphere))
            return PlanPocket(name, faces, rimName, first[..^4], box, second, sphere);
        if (TryTop(second, boxes, out box) && spheres.TryGetValue(first, out sphere))
            return PlanPocket(name, faces, rimName, second[..^4], box, first, sphere);
        return Fail("intersection-invalid", "Circle3 requires two spheres or a planar support and a sphere.");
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
        var rim = BoundaryEdge.Circle(rimName, new(first.Center + axis.ToVector() * offset, axis, radius, reference));
        if (faces.Count != 2 || faces.Any(face => face.Trim != rimName || face.Reverse)
            || faces[0].Keep is not (BoundaryKeep.Inside or BoundaryKeep.Outside) || faces[0].Keep != faces[1].Keep)
            return Fail("sphere-faces-invalid", "Trace two outward sphere faces with the same rim. Use Inside on both or Outside on both.");
        var firstFace = faces.FirstOrDefault(face => face.Trace == firstName && face.Operand == secondName);
        var secondFace = faces.FirstOrDefault(face => face.Trace == secondName && face.Operand == firstName);
        if (firstFace is null || secondFace is null)
            return Fail("sphere-faces-invalid", "Trace each intersecting sphere once, with the other sphere as its keep operand.");

        var inside = firstFace.Keep == BoundaryKeep.Inside;
        return KernelResult<BoundaryComposePlan>.Success(new(name,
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

        var rim = BoundaryEdge.Circle(rimName, new(new(sphere.Center.X, sphere.Center.Y, max.Z), Up, radius, XAxis));
        var topTrace = boxName + ".Top";
        var top = faces.FirstOrDefault(face => face.Trace == topTrace && face.Trim == rimName
            && face.Keep == BoundaryKeep.Outside && face.Operand == sphereName && !face.Reverse);
        var bowl = faces.FirstOrDefault(face => face.Trace == sphereName && face.Trim == rimName
            && face.Keep == BoundaryKeep.Below && face.Operand == topTrace && face.Reverse);
        if (faces.Count != 7 || top is null || bowl is null)
            return Fail("pocket-faces-invalid", "Trace the six box faces and a reversed spherical bowl. Trim the top Outside the sphere and the bowl Below the top.");

        var patches = new List<BoundaryComposeFace>();
        foreach (var (side, perimeter) in BoxPerimeters(box))
        {
            var trace = boxName + "." + side;
            var face = side == "Top" ? top : faces.FirstOrDefault(candidate => candidate.Trace == trace
                && candidate.Trim is null && candidate.Keep == BoundaryKeep.Whole && !candidate.Reverse);
            if (face is null)
                return Fail("pocket-faces-invalid", $"Trace the whole stock face '{trace}' once.");
            patches.Add(PlanarBoxFace(face.Name, trace, perimeter, side == "Top" ? rim.Backward : null));
        }
        patches.Add(SphericalFace(bowl, sphere, rim, positiveSide: false));
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));
    }

    private static IEnumerable<(string Side, Point3D[] Perimeter)> BoxPerimeters(BoundaryBox box)
    {
        var (min, max) = box;
        Point3D[] corners =
        [
            min, new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), max, new(min.X, max.Y, max.Z),
        ];
        return BoxSides.Select(side => (side.Name, side.Corners.Select(index => corners[index]).ToArray()));
    }

    private static BoundaryComposeFace PlanarBoxFace(string name, string trace, Point3D[] perimeter, BoundaryUse? hole = null)
    {
        var direction = perimeter[1] - perimeter[0];
        var normal = Direction3D.Create(direction.Cross(perimeter[2] - perimeter[0]));
        var support = SurfaceGeometry.FromPlane(new PlaneSurface(perimeter[0], normal, Direction3D.Create(direction)));
        return new(name, trace, support, perimeter, Trim: hole is { } use ? [use] : null);
    }

    private static BoundaryComposeFace SphericalFace(BoundaryFaceRequest face, BoundarySphere sphere, BoundaryEdge rim, bool positiveSide)
    {
        // Choosing the pole on the retained side makes the trim a latitude whose
        // increasing-U direction has the retained region on its left.
        var circle = rim.Curve.Circle3!.Value;
        var axis = positiveSide ? circle.Normal : Direction3D.Create(-circle.Normal.ToVector());
        var support = SurfaceGeometry.FromSphere(new SphereSurface(sphere.Center, axis, sphere.Radius, circle.XAxis));
        return new(face.Name, face.Trace, support, [],
            Trim: [new(rim, positiveSide == face.Reverse)], ReverseSurface: face.Reverse);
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
        if (plan.ParallelBox is { } block)
        {
            var built = ConvexStockPrimitives.ParallelBox(block.Box.Min, block.Box.Max, block.Shift);
            if (!built.IsSuccess) return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(built.Diagnostics);
            var mapped = built.Value.Topology.Faces.Select(f => new SemanticTopologyDescendant(block.Guide, "Face",
                SemanticTopologyRole.Unknown, block.Guide, Face: f.Id, ParentStableId: plan.Name)).ToArray();
            return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Success((built.Value,
                new(plan.Name, mapped, ["BoundaryCompose", "BoxNormalOffset"])));
        }
        if (plan.ParallelSpheroid is { } parallel)
        {
            var built = parallel.Box is { } stock
                ? ConvexStockPrimitives.ParallelBox(stock.Min, stock.Max, parallel.Shift, parallel.Meridian)
                : KernelResult<BrepBody>.Success(EllipsoidPrimitive.CreateParallel(parallel.Meridian));
            if (!built.IsSuccess) return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(built.Diagnostics);
            var mapped = built.Value.Topology.Faces.Where(f => built.Value.GetFaceSurface(f.Id).SurfaceOfRevolution.HasValue)
                .Select(f => new SemanticTopologyDescendant(parallel.Guide, "Face", SemanticTopologyRole.Unknown,
                    parallel.Guide, Face: f.Id, ParentStableId: plan.Name)).ToArray();
            return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Success((built.Value,
                new(plan.Name, mapped, ["BoundaryCompose", "SpheroidNormalOffset"])));
        }
        if (plan.RoundBoxBore is { } roundBox)
        {
            var lip = roundBox.Lip;
            var built = ConvexStockPrimitives.CreateRoundBoxWithToroidalBore(roundBox.Core.Min, roundBox.Core.Max,
                roundBox.Radius, new TorusSurface(lip.Center, lip.Axis, lip.MajorRadius, lip.MinorRadius,
                    Direction3D.Create(new(1, 0, 0))), roundBox.Floor?.Origin.Z);
            if (!built.IsSuccess) return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(built.Diagnostics);
            var roundedBody = built.Value;
            var mouth = roundedBody.Topology.Faces.Single(face => roundedBody.GetFaceSurface(face.Id).Torus?.Center == lip.Center);
            var top = roundedBody.Topology.Faces.Where(face => roundedBody.GetFaceSurface(face.Id).Plane is { } plane && plane.Normal.Z > 0d)
                .MaxBy(face => roundedBody.GetFaceSurface(face.Id).Plane!.Value.Origin.Z)!;
            var correspondence = new SemanticTopologyCorrespondence(plan.Name,
                [new(roundBox.Stock + ".Top", "Face", SemanticTopologyRole.Unknown, roundBox.Stock, Face: top.Id, ParentStableId: plan.Name),
                 new(roundBox.Bore, "Face", SemanticTopologyRole.Unknown, roundBox.Bore, Face: mouth.Id, ParentStableId: plan.Name)],
                ["BoundaryCompose", "RoundedStock", "ToroidalBore"]);
            return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Success((roundedBody, correspondence));
        }
        if (plan.Faces.Count == 0 && plan.Meridian is { } meridian)
        {
            var revolved = BrepRevolvedShell.Build(meridian.Spans.Select(span => span.Geometry).ToArray(),
                meridian.Frame, allowBoundedRimLimits: true);
            if (!revolved.IsSuccess) return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(revolved.Diagnostics);
            var realized = revolved.Value.SpanFaces.OrderBy(face => face.Key).Where(face => meridian.Spans[face.Key].Name is not null).Select(face =>
            {
                var span = meridian.Spans[face.Key];
                return new SemanticTopologyDescendant(span.Name!, "Face", SemanticTopologyRole.Unknown, span.Support,
                    Face: face.Value, ParentStableId: plan.Name);
            }).ToArray();
            return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Success((revolved.Value.Body,
                new(plan.Name, realized, ["BoundaryCompose", "AxialSection"])));
        }
        if (plan.FindShells)
        {
            var shells = Shells(plan.Faces); var whole = Build(plan with { FindShells = false, Faces = shells.SelectMany(s => s).ToArray() });
            if (!whole.IsSuccess || shells.Count == 1) return whole;
            // A void takes away from the volume that the outside holds.
            var ids = whole.Value.Body.Topology.Faces.Select(f => f.Id).ToArray(); var signed = new List<(IReadOnlyList<BoundaryComposeFace> Faces, double Volume)>(); var at = 0;
            foreach (var shell in shells)
            {
                var volume = 0d;
                foreach (var id in ids[at..(at += shell.Count)])
                    if (Kernel.Core.Brep.Verification.BrepBoundaryVolume.TryFaceTerm(whole.Value.Body, id, out var term, out _)) volume += term.Share; else return Fail("boundary-compose-shell-side: A shell cannot be told from a void.");
                signed.Add((shell, volume));
            }
            if (signed.Count(s => s.Volume > 0) != 1) return Fail($"boundary-compose-region-apart: The region is {signed.Count(s => s.Volume > 0)} separate solids. Let them overlap, or make them parts of an Assembly.");
            var ordered = signed.OrderByDescending(s => s.Volume).Select(s => s.Faces).ToArray();
            return Build(plan with { FindShells = false, Faces = ordered.SelectMany(s => s).ToArray(), VoidShells = ordered.Skip(1).Select(s => s.Count).ToArray() });
        }
        var topology = new TopologyBuilder();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var vertices = new Dictionary<Point3D, VertexId>();
        var edges = new Dictionary<(VertexId Start, VertexId End), EdgeId>();
        var trimEdges = new Dictionary<BoundaryEdge, EdgeId>(ReferenceEqualityComparer.Instance);
        var faces = new List<FaceId>();
        var descendants = new List<SemanticTopologyDescendant>();

        foreach (var patch in plan.Faces)
        {
            var loops = new List<LoopId>();
            if (patch.Perimeter.Count > 0)
            {
                var perimeter = patch.Perimeter;
                loops.Add(Loop(Enumerable.Range(0, perimeter.Count)
                    .Select(index => Line(perimeter[index], perimeter[(index + 1) % perimeter.Count])).ToArray()));
            }
            if (patch.Trim is { } trim)
                loops.Add(Loop(trim.Select(use => (TrimEdge(use.Edge), use.Reversed)).ToArray()));
            if (patch.SecondTrim is { } secondTrim)
                loops.Add(Loop(secondTrim.Select(use => (TrimEdge(use.Edge), use.Reversed)).ToArray()));
            foreach (var innerTrim in patch.InnerTrims)
                loops.Add(Loop(innerTrim.Select(use => (TrimEdge(use.Edge), use.Reversed)).ToArray()));
            var face = topology.AddFace(loops);
            if (patch.InnerTrims.Count > 0 || patch.SecondTrim is not null && (patch.SecondTrimIsHole || patch.Support.Kind == SurfaceGeometryKind.Plane)
                && loops.Count == 2)
            {
                bindings.AddFaceBoundaryRoleBinding(new(face, loops[0], FaceBoundaryRole.Outer));
                foreach (var inner in loops.Skip(1)) bindings.AddFaceBoundaryRoleBinding(new(face, inner, FaceBoundaryRole.Inner));
            }
            var surface = new SurfaceGeometryId(face.Value);
            geometry.AddSurface(surface, patch.Support);
            bindings.AddFaceBinding(new(face, surface, IsAlignedWithSurface: !patch.ReverseSurface));
            if (patch.Trim is { } primary) BindPcurves(primary, loops[patch.Perimeter.Count > 0 ? 1 : 0], face, surface);
            if (patch.SecondTrim is { } secondary) BindPcurves(secondary, loops[loops.Count - patch.InnerTrims.Count - 1], face, surface);
            for (var i = 0; i < patch.InnerTrims.Count; i++)
                BindPcurves(patch.InnerTrims[i], loops[loops.Count - patch.InnerTrims.Count + i], face, surface);
            faces.Add(face);
            descendants.Add(new(patch.Name, "Face", SemanticTopologyRole.Unknown, patch.Trace,
                Face: face, ParentStableId: plan.Name));
        }
        BrepBodyShellRepresentation? shellRepresentation = null;
        var voids = plan.VoidFaceCount > 0 ? [plan.VoidFaceCount] : plan.VoidShells;
        if (voids.Count > 0)
        {
            var split = faces.Count - voids.Sum();
            var outer = topology.AddShell(faces[..split]);
            var inner = voids.Select(count => { var shell = topology.AddShell(faces[split..(split + count)]); split += count; return shell; }).ToArray();
            shellRepresentation = new(outer, inner) { InnerFacesPointIntoVoid = true };
            topology.AddBody(shellRepresentation.OrderedShellIds);
        }
        else topology.AddBody([topology.AddShell(faces)]);
        var body = new BrepBody(topology.Model, geometry, bindings, vertices.ToDictionary(pair => pair.Value, pair => pair.Key),
            shellRepresentation: shellRepresentation);
        var validation = BrepBindingValidator.Validate(body, requireAllEdgeAndFaceBindings: true);
        if (!validation.IsSuccess) return KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(validation.Diagnostics);
        if (topology.Model.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2
            || uses.Count(use => use.IsReversed) != 1))
            return Fail("boundary-compose-shell-open: The shell requires two oppositely oriented uses of every edge.");
        var pinches = TopologyGraphValidator.CountPinchedVertices(topology.Model);
        if ((pinches > 0) != plan.Pinched)
            return Fail(plan.Pinched ? "boundary-compose-pinch-absent: The selected region has no pinched vertex."
                : "boundary-compose-pinch-unsupported: The boundary has a vertex with disconnected face fans.");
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
        void Bind(EdgeId edge, CurveGeometry curve, ParameterInterval interval)
        {
            var id = new CurveGeometryId(edge.Value);
            geometry.AddCurve(id, curve);
            bindings.AddEdgeBinding(new(edge, id, interval));
        }
        EdgeId TrimEdge(BoundaryEdge trim)
        {
            if (trimEdges.TryGetValue(trim, out var edge)) return edge;
            edge = topology.AddEdge(VertexAt(trim.Start), VertexAt(trim.End));
            trimEdges.Add(trim, edge);
            Bind(edge, trim.Curve, trim.Interval);
            if (trim.Name is { } name) descendants.Add(new(name, "Edge", SemanticTopologyRole.Unknown, name, Edge: edge));
            return edge;
        }
        void BindPcurves(IReadOnlyList<BoundaryUse> uses, LoopId loop, FaceId face, SurfaceGeometryId surface)
        {
            var coedges = topology.Model.GetLoop(loop).CoedgeIds;
            for (var i = 0; i < uses.Count; i++)
                if (uses[i].Pcurve is { } pcurve)
                    bindings.AddPcurveBinding(new(coedges[i], face, surface, pcurve));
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
            Bind(edge, CurveGeometry.FromLine(new Line3Curve(a, Direction3D.Create(delta))), new(0d, delta.Length));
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

    private static List<IReadOnlyList<BoundaryComposeFace>> Shells(IReadOnlyList<BoundaryComposeFace> faces)
    {
        var by = new Dictionary<BoundaryEdge, List<BoundaryComposeFace>>(ReferenceEqualityComparer.Instance);
        static IEnumerable<BoundaryEdge> Edges(BoundaryComposeFace f) => (f.Trim ?? []).Concat(f.SecondTrim ?? []).Concat(f.InnerTrims.SelectMany(t => t)).Select(u => u.Edge);
        foreach (var f in faces) foreach (var e in Edges(f)) if (by.TryGetValue(e, out var on)) on.Add(f); else by[e] = [f];
        var seen = new HashSet<BoundaryComposeFace>(ReferenceEqualityComparer.Instance); var shells = new List<IReadOnlyList<BoundaryComposeFace>>();
        foreach (var f in faces)
        {
            if (!seen.Add(f)) continue;
            var shell = new List<BoundaryComposeFace> { f }; for (var i = 0; i < shell.Count; i++) foreach (var e in Edges(shell[i])) foreach (var next in by[e]) if (seen.Add(next)) shell.Add(next);
            shells.Add(shell);
        }
        return shells;
    }

    private static KernelResult<(BrepBody, SemanticTopologyCorrespondence)> Fail(string message) =>
        KernelResult<(BrepBody, SemanticTopologyCorrespondence)>.Failure(
            [new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, "FirmamentV2.BoundaryCompose")]);
}
