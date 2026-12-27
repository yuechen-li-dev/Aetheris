using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Materializer;

public sealed record RevolveBRepPlan(
    string StableId, string ProfileStableId, string AxisStableId, ConstructionPlane Frame,
    Point3D AxisOrigin, Direction3D AxisDirection, Direction3D RadialDirection,
    double SweepRadians, bool IsFull, string DeterministicSignature,
    IReadOnlyList<string> SurfaceRoles, IReadOnlyList<string> Diagnostics);

public sealed record ResolvedProfileRevolveResult(
    BrepBody? Body, RevolveBRepPlan? Plan, IReadOnlyList<string> Diagnostics,
    IReadOnlyDictionary<string, FaceId>? SemanticFaces = null)
{
    public bool Succeeded => Body is not null && Plan is not null;
}

/// <summary>
/// Authoritative bounded revolution plan/materializer. The source Profile remains the only
/// boundary authority; periodic seams are representational and partial caps are semantic.
/// </summary>
public static class ResolvedProfileRevolveEmitter
{
    private const double Tol = 1e-7;

    public static ResolvedProfileRevolveResult TryEmit(ResolvedRevolve revolve)
        => TryEmit(revolve, allowPartialInnerLoops: false);

    internal static ResolvedProfileRevolveResult TryEmitProfileArc(ResolvedRevolve revolve)
        => TryEmit(revolve, allowPartialInnerLoops: true);

    private static ResolvedProfileRevolveResult TryEmit(ResolvedRevolve revolve, bool allowPartialInnerLoops)
    {
        var diagnostics = new List<string>();
        var validation = ResolvedProfile2DValidator.Validate(revolve.Profile);
        if (!validation.IsValid) diagnostics.AddRange(validation.Diagnostics);
        var sourceOrigin = new Point3D(revolve.Axis.Origin.X, revolve.Axis.Origin.Y, revolve.Axis.Origin.Z);
        var sourceDirection = new Vector3D(revolve.Axis.Direction.X, revolve.Axis.Direction.Y, revolve.Axis.Direction.Z);
        if (!Direction3D.TryCreate(sourceDirection, out var sourceAxis)) diagnostics.Add($"firmament-revolve-axis-zero-direction:{revolve.Name}");
        var sweepMagnitude = Math.Abs(revolve.SweepRadians);
        var isFull = Math.Abs(sweepMagnitude - 2d * Math.PI) <= Tol;
        if (!double.IsFinite(sweepMagnitude) || sweepMagnitude <= Tol) diagnostics.Add($"firmament-revolve-zero-angle:{revolve.Name}");
        if (sweepMagnitude > 2d * Math.PI + Tol) diagnostics.Add($"firmament-revolve-angle-out-of-range:{revolve.Name}");
        if (diagnostics.Count != 0) return new(null, null, diagnostics.Distinct(StringComparer.Ordinal).ToArray());

        var frame = revolve.Profile.EffectiveConstructionPlane;
        var localAxisOrigin = frame.ToLocal(sourceOrigin);
        var localDx = sourceAxis.ToVector().Dot(frame.AxisX.ToVector());
        var localDy = sourceAxis.ToVector().Dot(frame.AxisY.ToVector());
        var localLength = Math.Sqrt(localDx * localDx + localDy * localDy);
        if (Math.Abs(localAxisOrigin.Z) > Tol || localLength <= Tol || Math.Abs(sourceAxis.ToVector().Dot(frame.AxisZ.ToVector())) > Tol)
            return new(null, null, [$"firmament-revolve-axis-not-in-profile-plane:{revolve.Name}"]);
        localDx /= localLength; localDy /= localLength;

        if (revolve.Profile.Loops.Count > 1 && (!allowPartialInnerLoops || isFull))
        {
            if (!TryNestedSection(revolve.Profile, Radius, out var nested) || revolve.SweepRadians < 0)
                return new(null, null, [$"firmament-revolve-inner-loops-not-supported:{revolve.Name}"]);
            revolve = revolve with { Profile = nested };
        }
        var firstNonAxis = revolve.Profile.Loops[0].Segments
            .SelectMany(segment => Endpoints(segment.Geometry))
            .FirstOrDefault(point => Math.Abs(Radius(point)) > Tol);
        var sideSign = Math.Sign(Radius(firstNonAxis));
        if (sideSign == 0) sideSign = 1;
        var radialVector = frame.ToWorldVector((-localDy * sideSign, localDx * sideSign));
        var radialDirection = Direction3D.Create(radialVector);
        var axisDirection = sourceAxis;
        var segments = revolve.Profile.Loops.SelectMany(loop => loop.Segments).ToArray();
        var roles = segments.Select(segment => "RevolvedSpan:" + segment.Name)
            .Concat(isFull ? [] : ["Start", "End"]).ToArray();
        var signatureText = string.Join("|", revolve.StableId, revolve.Profile.Name, revolve.Axis.StableId,
            revolve.SweepRadians.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            string.Join(";", segments.Select(s => s.Name + ":" + s.Geometry)));
        var signature = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signatureText)));
        var plan = new RevolveBRepPlan(revolve.StableId, "profile:" + revolve.Profile.Name, revolve.Axis.StableId, frame,
            sourceOrigin, axisDirection, radialDirection, revolve.SweepRadians, isFull, signature, roles,
            ["revolve-profile-authoritative", "revolve-axis-explicit", isFull ? "revolve-periodic-seam" : "revolve-semantic-radial-caps"]);

        if (revolve.Profile.Loops.Count > 1)
            return EmitGeneral(revolve, plan, localAxisOrigin, localDx, localDy, sideSign, sweepMagnitude);
        if (isFull && TryEmitSphere(revolve, plan, localAxisOrigin, localDx, localDy, out var sphere)) return sphere;
        if (isFull && TryEmitAxisClosedStack(revolve, plan, localAxisOrigin, localDx, localDy, sideSign, out var stack)) return stack;
        if (isFull && TryEmitAxisClosedMeridian(revolve, plan, localAxisOrigin, localDx, localDy, sideSign, out var axisClosed)) return axisClosed;
        if (isFull && TryEmitCubicTip(revolve, plan, localAxisOrigin, localDx, localDy, sideSign, out var cubicTip)) return cubicTip;
        return EmitGeneral(revolve, plan, localAxisOrigin, localDx, localDy, sideSign, sweepMagnitude);

        double Radius((double X, double Y) point) => localDx * (point.Y - localAxisOrigin.Y) - localDy * (point.X - localAxisOrigin.X);
    }

    // Prove strict containment before admitting a second loop. Keep the outer
    // walk CCW and the cavity clockwise in the positive (radius, height) frame.
    private static bool TryNestedSection(ResolvedProfile2D profile, Func<(double X, double Y), double> radius,
        out ResolvedProfile2D nested)
    {
        nested = profile;
        if (profile.Loops.Count != 2) return false;
        var outer = profile.Loops.Single(l => l.IsOuter);
        var inner = profile.Loops.Single(l => !l.IsOuter);
        if (outer.Segments is [{ Geometry: LineArcFullCircle2D a }] && inner.Segments is [{ Geometry: LineArcFullCircle2D b }])
        {
            if (a.Center != b.Center || a.Radius <= b.Radius + Tol || b.Radius <= Tol
                || radius(a.Center) >= -a.Radius - Tol) return false;
            static ResolvedProfileLoop2D Split(ResolvedProfileLoop2D loop, LineArcFullCircle2D circle, double sweep)
            {
                var source = loop.Segments[0];
                return loop with { Segments = [
                    source with { Geometry = new LineArcCircularArc2D(circle.Center, circle.Radius, 0, sweep) },
                    source with { Name = source.Name + ".Return", Geometry = new LineArcCircularArc2D(circle.Center, circle.Radius, sweep, sweep) }
                ] };
            }
            nested = profile with { Loops = [Split(outer, a, Math.PI), Split(inner, b, -Math.PI)] };
            return true;
        }
        if (profile.Loops.SelectMany(l => l.Segments).Any(s => s.Geometry is not LineArcLineSegment2D)) return false;
        var walls = outer.Segments.Select(s => (LineArcLineSegment2D)s.Geometry).ToArray();
        var well = inner.Segments.Select(s => (LineArcLineSegment2D)s.Geometry).ToArray();
        if (walls.Any(w => radius(w.Start) >= -Tol)) return false;
        foreach (var edge in walls)
        {
            var dx = edge.End.X - edge.Start.X;
            var dy = edge.End.Y - edge.Start.Y;
            double Distance((double X, double Y) p) =>
                (dx * (p.Y - edge.Start.Y) - dy * (p.X - edge.Start.X)) / double.Hypot(dx, dy);
            if (walls.Any(w => Distance(w.Start) < -Tol) || well.Any(w => Distance(w.Start) <= Tol)) return false;
        }
        var (area, uncertainty) = ResolvedProfile2DValidator.LoopArea(well);
        if (Math.Abs(area) <= uncertainty) return false;
        if (area > 0)
            inner = inner with { Segments = inner.Segments.Reverse().Select(s =>
            {
                var line = (LineArcLineSegment2D)s.Geometry;
                return s with { Geometry = new LineArcLineSegment2D(line.End, line.Start) };
            }).ToArray() };
        nested = profile with { Loops = [outer, inner] };
        return true;
    }

    private static bool TryEmitCubicTip(ResolvedRevolve revolve, RevolveBRepPlan plan,
        (double X, double Y, double Z) origin, double dx, double dy, int sideSign, out ResolvedProfileRevolveResult result)
    {
        result = default!;
        var sections = revolve.Profile.Loops[0].Segments;
        if (sections.Count != 3 || sections.Count(s => s.Geometry is LineArcCubicBezier2D) != 1
            || sections.Count(s => s.Geometry is LineArcLineSegment2D) != 2) return false;
        var wall = sections.Single(s => s.Geometry is LineArcCubicBezier2D);
        var curve = (LineArcCubicBezier2D)wall.Geometry;
        double Radius((double X, double Y) p) => sideSign * (dx * (p.Y - origin.Y) - dy * (p.X - origin.X));
        double Axial((double X, double Y) p) => dx * (p.X - origin.X) + dy * (p.Y - origin.Y);
        if (double.Abs(Radius(curve.End)) <= Tol)
            curve = new(curve.End, curve.Control2, curve.Control1, curve.Start);
        var poleZ = Axial(curve.Start);
        var rimZ = Axial(curve.End);
        var rimRadius = Radius(curve.End);
        var sign = double.Sign(rimZ - poleZ);
        if (double.Abs(Radius(curve.Start)) > Tol || Radius(curve.Control1) <= Tol || Radius(curve.Control2) <= Tol
            || rimRadius <= Tol || double.Abs(poleZ - rimZ) <= Tol
            || double.Abs(Axial(curve.Control1) - poleZ) > Tol
            || (Axial(curve.Control2) - poleZ) * sign < -Tol || (rimZ - Axial(curve.Control2)) * sign < -Tol) return false;
        var cap = sections.FirstOrDefault(section => section.Geometry is LineArcLineSegment2D line
            && double.Abs(Axial(line.Start) - rimZ) <= Tol && double.Abs(Axial(line.End) - rimZ) <= Tol);
        if (cap is null) return false;
        var closure = (LineArcLineSegment2D)sections.Single(section => section != wall && section != cap).Geometry;
        if (double.Abs(Radius(closure.Start)) > Tol || double.Abs(Radius(closure.End)) > Tol) return false;

        var axis = plan.AxisDirection.ToVector();
        var radial = plan.RadialDirection.ToVector();
        Point3D OnAxis(double z) => plan.AxisOrigin + axis * z;
        var pole = OnAxis(poleZ);
        var first = pole + radial * Radius(curve.Control1);
        var second = OnAxis(Axial(curve.Control2)) + radial * Radius(curve.Control2);
        var rim = BoundaryEdge.Circle(null, new(OnAxis(rimZ), plan.AxisDirection, rimRadius, plan.RadialDirection));
        var spline = new BSpline3Curve(3, [pole, first, second, rim.Start], [4, 4], [0d, 1d],
            "UNSPECIFIED", false, false, "UNSPECIFIED");
        var surface = new SurfaceOfRevolutionSurface(CurveGeometry.FromBSpline(spline), plan.AxisOrigin, plan.AxisDirection);
        var built = BoundaryComposeMaterializer.Build(BoundaryComposePlanner.PlanRevolvedTip(revolve.Name, wall.Name,
            cap.Name, surface, new(0d, 1d), pole, rim, sameSense: sign > 0));
        if (!built.IsSuccess)
        {
            result = new(null, plan, built.Diagnostics.Select(d => d.Message).ToArray());
            return true;
        }
        var faces = built.Value.Correspondence.Descendants.Where(item => item.Face.HasValue).ToDictionary(
            item => "RevolvedSpan:" + item.SourceStableId, item => item.Face!.Value, StringComparer.Ordinal);
        result = new(built.Value.Body, plan with { SurfaceRoles = faces.Keys.ToArray() }, plan.Diagnostics, faces);
        return true;
    }

    private static bool TryEmitAxisClosedMeridian(ResolvedRevolve revolve, RevolveBRepPlan plan,
        (double X, double Y, double Z) origin, double dx, double dy, int sideSign,
        out ResolvedProfileRevolveResult result)
    {
        result = default!;
        var sections = revolve.Profile.Loops[0].Segments.ToArray();
        var hasArcs = sections.Any(segment => segment.Geometry is LineArcCircularArc2D);
        var closures = sections.Count(segment => segment.Geometry is LineArcLineSegment2D line
            && Math.Abs(Local(line.Start).X) <= Tol && Math.Abs(Local(line.End).X) <= Tol);
        if (closures is not (1 or 2)
            || sections.Any(segment => segment.Geometry is not (LineArcLineSegment2D or LineArcCircularArc2D))) return false;

        var meridian = sections.Select<ResolvedProfileSegment2D, PlanarSpan>(segment => segment.Geometry switch
        {
            LineArcLineSegment2D line => new PlanarLine(Local(line.Start), Local(line.End)),
            LineArcCircularArc2D arc => ProjectArc(arc),
            _ => throw new InvalidOperationException("Expected a line or circular arc in the meridian."),
        }).ToArray();
        // Flat-ended polygon stacks stay with the monotone stack planner.
        if (!hasArcs && closures == 1 && !meridian.OfType<PlanarLine>().Any(line =>
            (Math.Abs(line.Start.X) <= Tol) != (Math.Abs(line.End.X) <= Tol)
            && Math.Abs(line.Start.Y - line.End.Y) > Tol))
            return false;
        var reversed = LineArcInset.SignedArea(meridian) < 0;
        var emitted = BrepRevolvedShell.Build(meridian,
            new(plan.AxisOrigin, plan.AxisDirection, plan.RadialDirection), allowBoundedRimLimits: true);
        if (!emitted.IsSuccess)
        {
            result = new(null, plan, emitted.Diagnostics.Select(d => d.Message).ToArray());
            return true;
        }
        var faces = emitted.Value.SpanFaces.ToDictionary(
            span => "RevolvedSpan:" + sections[reversed ? sections.Length - span.Key - 1 : span.Key].Name,
            span => span.Value, StringComparer.Ordinal);
        result = new(emitted.Value.Body, plan with { SurfaceRoles = faces.Keys.ToArray() }, plan.Diagnostics, faces);
        return true;

        (double X, double Y) Local((double X, double Y) point)
        {
            var x = point.X - origin.X;
            var y = point.Y - origin.Y;
            return (sideSign * (dx * y - dy * x), dx * x + dy * y);
        }

        PlanarArc ProjectArc(LineArcCircularArc2D arc)
        {
            var center = Local(arc.Center);
            var start = Local(Endpoints(arc)[0]);
            return new(center, arc.Radius, Math.Atan2(start.Y - center.Y, start.X - center.X), -sideSign * arc.SweepAngleRadians);
        }
    }

    // A flat-ended solid of revolution is the same analytic stack already used
    // by circular rim chamfers. Erase only the non-material axis closure; keep
    // both radial cap identities and every strictly monotone outer span.
    private static bool TryEmitAxisClosedStack(ResolvedRevolve revolve, RevolveBRepPlan plan,
        (double X, double Y, double Z) origin, double dx, double dy, int sideSign,
        out ResolvedProfileRevolveResult result)
    {
        result = default!;
        var segments = revolve.Profile.Loops[0].Segments;
        if (segments.Count < 4 || segments.Any(s => s.Geometry is not LineArcLineSegment2D)) return false;
        double Radius((double X, double Y) p) => sideSign * (dx * (p.Y - origin.Y) - dy * (p.X - origin.X));
        double Axial((double X, double Y) p) => dx * (p.X - origin.X) + dy * (p.Y - origin.Y);
        var axis = segments.Select((s, i) => (Line: (LineArcLineSegment2D)s.Geometry, Index: i))
            .Where(s => Math.Abs(Radius(s.Line.Start)) <= Tol && Math.Abs(Radius(s.Line.End)) <= Tol).ToArray();
        if (axis.Length != 1) return false;
        var ordered = Enumerable.Range(1, segments.Count - 1).Select(i => segments[(axis[0].Index + i) % segments.Count]).ToArray();
        var first = (LineArcLineSegment2D)ordered[0].Geometry;
        var last = (LineArcLineSegment2D)ordered[^1].Geometry;
        if (Math.Abs(Axial(first.Start) - Axial(first.End)) > Tol || Math.Abs(Axial(last.Start) - Axial(last.End)) > Tol) return false;
        var outer = ordered.Skip(1).SkipLast(1).ToArray();
        var points = new[] { first.End }.Concat(outer.Select(s => ((LineArcLineSegment2D)s.Geometry).End))
            .Select(p => new ProfilePoint2D(Radius(p), Axial(p))).ToArray();
        if (points.Any(p => p.X <= Tol)) return false;
        var ascending = points[^1].Y > points[0].Y;
        if (!ascending) { Array.Reverse(points); Array.Reverse(outer); }
        if (points.Zip(points.Skip(1)).Any(p => p.Second.Y <= p.First.Y + Tol)) return false;
        var frame = new ExtrudeFrame3D(plan.AxisOrigin, plan.AxisDirection, plan.RadialDirection);
        var topology = RevolvedProfileStackEmitter.Plan(points, frame, new(plan.AxisOrigin, plan.AxisDirection.ToVector()));
        if (!topology.IsSuccess) return false;
        var emitted = RevolvedProfileStackEmitter.Emit(topology.Value);
        if (!emitted.Succeeded)
        { result = new(null, plan, emitted.Diagnostics); return true; }
        var faces = outer.Select((s, i) => (Name: "RevolvedSpan:" + s.Name, Face: emitted.SideFaces[i]))
            .ToDictionary(p => p.Name, p => p.Face, StringComparer.Ordinal);
        faces["RevolvedSpan:" + ordered[0].Name] = ascending ? emitted.BottomFace : emitted.TopFace;
        faces["RevolvedSpan:" + ordered[^1].Name] = ascending ? emitted.TopFace : emitted.BottomFace;
        result = new(emitted.Body, plan with { SurfaceRoles = faces.Keys.ToArray() },
            plan.Diagnostics.Concat(emitted.Diagnostics).Append("revolve-axis-closure-erased:flat-ended-monotone-line-stack").ToArray(), faces);
        return true;
    }

    private static ResolvedProfileRevolveResult EmitGeneral(ResolvedRevolve revolve, RevolveBRepPlan plan,
        (double X, double Y, double Z) localAxisOrigin, double localDx, double localDy, int sideSign, double sweep)
    {
        var loops = revolve.Profile.Loops.OrderByDescending(loop => loop.IsOuter).ToArray();
        IReadOnlyList<ResolvedProfileSegment2D> segments = loops.SelectMany(loop => loop.Segments).ToArray();
        var rotationAxis = revolve.SweepRadians < 0d ? Direction3D.Create(-plan.AxisDirection.ToVector()) : plan.AxisDirection;
        if (segments.Any(segment => segment.Geometry is LineArcFullCircle2D or LineArcFullEllipse2D))
            return new(null, plan, [$"firmament-revolve-full-closed-curve-materialization-not-supported:{revolve.Name}"]);
        var hasEllipse = segments.Any(s => s.Geometry is LineArcEllipticArc2D);
        var unsupported = segments.FirstOrDefault(segment => segment.Geometry is not (LineArcLineSegment2D or LineArcCircularArc2D)
            && !(plan.IsFull && revolve.SweepRadians > 0d && segment.Geometry is LineArcEllipticArc2D arc && ClearOfAxis(arc))
            && !(plan.IsFull && revolve.SweepRadians > 0d && segment.Geometry is LineArcCubicBezier2D cubic
                && Radius(cubic.Start) > Tol && Radius(cubic.End) > Tol
                && Radius(cubic.Control1) > Tol && Radius(cubic.Control2) > Tol));
        if (unsupported is not null)
            return new(null, plan, [$"firmament-revolve-profile-curve-materialization-not-supported:{revolve.Name}:{unsupported.Name}"]);

        var starts = segments.Select(segment => Endpoints(segment.Geometry)[0]).ToArray();
        var radii = starts.Select(Radius).ToArray();
        // A straight closure on the axis sweeps no face. Its radial neighbours
        // sweep disks, each bounded by just the nonzero ring.
        bool OnAxis(int i) => Math.Abs(radii[i]) <= Tol;
        if (radii.Any(radius => radius <= Tol) && !HasFlatCaps())
            return new(null, plan, [$"firmament-revolve-axis-touch-materialization-not-supported:{revolve.Name}"]);

        var builder = new TopologyBuilder();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var semanticFaces = new Dictionary<string, FaceId>(StringComparer.Ordinal);
        var startVertices = starts.Select((_, i) => OnAxis(i) ? default : builder.AddVertex()).ToArray();
        var endVertices = plan.IsFull ? startVertices : starts.Select(_ => builder.AddVertex()).ToArray();
        var startEdges = new EdgeId?[segments.Count];
        var endEdges = new EdgeId?[segments.Count];
        var angularEdges = new EdgeId[segments.Count];
        var vertexPoints = new Dictionary<VertexId, Point3D>();
        var curveId = 1;
        var surfaceId = 1;
        var ranges = new List<(int Start, int Count)>(loops.Length);
        var successors = new int[segments.Count];
        var first = 0;
        foreach (var loop in loops)
        {
            var count = loop.Segments.Count;
            ranges.Add((first, count));
            for (var i = 0; i < count; i++) successors[first + i] = first + (i + 1) % count;
            first += count;
        }

        for (var i = 0; i < starts.Length; i++)
        {
            if (OnAxis(i)) continue;
            var start = World(starts[i], 0d);
            var end = World(starts[i], sweep);
            vertexPoints[startVertices[i]] = start;
            vertexPoints[endVertices[i]] = end;
            angularEdges[i] = builder.AddEdge(startVertices[i], endVertices[i]);
            var center = plan.AxisOrigin + plan.AxisDirection.ToVector() * Axial(starts[i]);
            var circle = new Circle3Curve(center, rotationAxis, radii[i], Direction3D.Create(start - center));
            var id = new CurveGeometryId(curveId++);
            geometry.AddCurve(id, CurveGeometry.FromCircle(circle));
            bindings.AddEdgeBinding(new EdgeGeometryBinding(angularEdges[i], id, new ParameterInterval(0d, plan.IsFull ? 2d * Math.PI : sweep)));
        }

        for (var i = 0; i < segments.Count; i++)
        {
            var next = successors[i];
            if (OnAxis(i) && OnAxis(next)) continue;
            var periodicPlanarAnnulus = plan.IsFull && segments[i].Geometry is LineArcLineSegment2D radial
                && Math.Abs(Axial(radial.Start) - Axial(radial.End)) <= Tol;
            if (!periodicPlanarAnnulus)
            {
                startEdges[i] = builder.AddEdge(startVertices[i], startVertices[next]);
                BindProfileCurve(startEdges[i]!.Value, segments[i].Geometry, 0d);
            }
            if (!plan.IsFull)
            {
                endEdges[i] = builder.AddEdge(endVertices[i], endVertices[next]);
                BindProfileCurve(endEdges[i]!.Value, segments[i].Geometry, sweep);
            }
            else endEdges[i] = startEdges[i];
        }

        var sideFaces = new List<FaceId>();
        // The loop is counterclockwise in the construction plane. Reversing
        // the axis reverses its winding in (radius, axial), including both disks.
        var reflectedMeridian = plan.IsFull && revolve.SweepRadians > 0d && sideSign > 0;
        var reversePeriodicLoop = plan.IsFull && revolve.SweepRadians > 0d && !reflectedMeridian;
        for (var i = 0; i < segments.Count; i++)
        {
            var next = successors[i];
            if (OnAxis(i) && OnAxis(next)) continue;
            var startRing = reversePeriodicLoop ? Use.Forward(angularEdges[i]) : Use.Reversed(angularEdges[i]);
            var endRing = reversePeriodicLoop ? Use.Reversed(angularEdges[next]) : Use.Forward(angularEdges[next]);
            var face = OnAxis(i) ? AddFace(builder, [endRing])
                : OnAxis(next) ? AddFace(builder, [startRing])
                : startEdges[i].HasValue
                ? AddFace(builder, reversePeriodicLoop
                    ? [startRing, Use.Forward(endEdges[i]!.Value), endRing, Use.Reversed(startEdges[i]!.Value)]
                    : [Use.Forward(startEdges[i]!.Value), endRing, Use.Reversed(endEdges[i]!.Value), startRing])
                : AddAnnulus(builder, bindings, (endRing, radii[next]), (startRing, radii[i]));
            sideFaces.Add(face);
            semanticFaces["RevolvedSpan:" + segments[i].Name] = face;
            var sid = new SurfaceGeometryId(surfaceId++);
            var surface = SideSurface(segments[i].Geometry);
            geometry.AddSurface(sid, surface);
            bindings.AddFaceBinding(new FaceGeometryBinding(face, sid, SideSameSense(segments[i].Geometry, surface)));
        }

        var faces = new List<FaceId>(sideFaces);
        if (!plan.IsFull)
        {
            var startFace = AddTerminal(startEdges, reverse: true);
            var endFace = AddTerminal(endEdges, reverse: false);
            faces.Add(startFace); faces.Add(endFace);
            semanticFaces["Start"] = startFace; semanticFaces["End"] = endFace;
            var startNormal = Direction3D.Create(-rotationAxis.ToVector().Cross(plan.RadialDirection.ToVector()));
            var endRadial = Direction3D.Create(Rotate(plan.RadialDirection.ToVector(), rotationAxis, sweep));
            var endNormal = Direction3D.Create(rotationAxis.ToVector().Cross(endRadial.ToVector()));
            var s0 = new SurfaceGeometryId(surfaceId++); geometry.AddSurface(s0, SurfaceGeometry.FromPlane(new PlaneSurface(plan.AxisOrigin, startNormal, plan.AxisDirection))); bindings.AddFaceBinding(new(startFace, s0));
            var s1 = new SurfaceGeometryId(surfaceId); geometry.AddSurface(s1, SurfaceGeometry.FromPlane(new PlaneSurface(plan.AxisOrigin, endNormal, plan.AxisDirection))); bindings.AddFaceBinding(new(endFace, s1));
        }
        BrepBodyShellRepresentation? shells = null;
        if (plan.IsFull && ranges.Count == 2)
        {
            var split = ranges[1].Start;
            shells = new(builder.AddShell(faces[..split]), [builder.AddShell(faces[split..])]) { InnerFacesPointIntoVoid = true };
            builder.AddBody(shells.OrderedShellIds);
        }
        else builder.AddBody([builder.AddShell(faces)]);
        var body = new BrepBody(builder.Model, geometry, bindings, vertexPoints, shellRepresentation: shells);
        var validation = BrepBindingValidator.Validate(body, requireAllEdgeAndFaceBindings: true);
        return validation.IsSuccess
            ? new(body, plan, plan.Diagnostics.Concat(["revolve-brep-plan-consumed"]).ToArray(), semanticFaces)
            : new(null, plan, validation.Diagnostics.Select(d => d.Message).ToArray());

        bool HasFlatCaps()
        {
            if (!hasEllipse || loops.Length != 1 || radii.Any(r => r < -Tol)) return false;
            var closures = 0;
            for (var i = 0; i < segments.Count; i++)
            {
                if (segments[i].Geometry is LineArcEllipticArc2D) continue;
                if (segments[i].Geometry is not LineArcLineSegment2D line) return false;
                var next = (i + 1) % segments.Count;
                if (OnAxis(i) && OnAxis(next)) closures++;
                else if (OnAxis(i) != OnAxis(next) && Math.Abs(Axial(line.Start) - Axial(line.End)) > Tol) return false;
            }
            return closures == 1;
        }

        bool ClearOfAxis(LineArcEllipticArc2D arc)
        {
            // Signed radius is c + a cos(t) + b sin(t). Check the interior
            // minimum as well as the endpoints, including a trim across zero.
            if (Radius(arc.Start) <= Tol || Radius(arc.End) <= Tol) return false;
            var center = Radius(arc.Ellipse.Center);
            var a = Radius(arc.Ellipse.Evaluate(0)) - center;
            var b = Radius(arc.Ellipse.Evaluate(Math.PI / 2)) - center;
            var delta = (Math.Atan2(-b, -a) - arc.StartAngleRadians) * Math.Sign(arc.SweepAngleRadians);
            var angle = (delta % Math.Tau + Math.Tau) % Math.Tau;
            return angle > Math.Abs(arc.SweepAngleRadians) || center - double.Hypot(a, b) > Tol;
        }

        FaceId AddTerminal(EdgeId?[] edges, bool reverse)
        {
            var boundaries = ranges.Select(range =>
            {
                var span = edges.Skip(range.Start).Take(range.Count);
                return (IReadOnlyList<Use>)(reverse
                    ? span.Reverse().Select(edge => Use.Reversed(edge!.Value)).ToArray()
                    : span.Select(edge => Use.Forward(edge!.Value)).ToArray());
            }).ToArray();
            var face = AddFaceWithLoops(builder, boundaries);
            if (boundaries.Length > 1)
            {
                var loopIds = builder.Model.GetFace(face).LoopIds;
                for (var i = 0; i < loopIds.Count; i++)
                    bindings.AddFaceBoundaryRoleBinding(new(face, loopIds[i], i == 0 ? FaceBoundaryRole.Outer : FaceBoundaryRole.Inner));
            }
            return face;
        }

        double Radius((double X, double Y) point) => sideSign * (localDx * (point.Y - localAxisOrigin.Y) - localDy * (point.X - localAxisOrigin.X));
        double Axial((double X, double Y) point) => localDx * (point.X - localAxisOrigin.X) + localDy * (point.Y - localAxisOrigin.Y);
        Point3D World((double X, double Y) point, double angle) => plan.AxisOrigin + plan.AxisDirection.ToVector() * Axial(point) + Rotate(plan.RadialDirection.ToVector() * Radius(point), rotationAxis, angle);
        void BindProfileCurve(EdgeId edge, LineArcProfileCurve2D curve, double angle)
        {
            var (worldCurve, interval) = WorldCurve(curve, angle, World);
            var id = new CurveGeometryId(curveId++); geometry.AddCurve(id, worldCurve); bindings.AddEdgeBinding(new(edge, id, interval));
        }
        SurfaceGeometry SideSurface(LineArcProfileCurve2D curve)
        {
            if (curve is LineArcLineSegment2D line)
            {
                var r0 = Radius(line.Start); var r1 = Radius(line.End); var a0 = Axial(line.Start); var a1 = Axial(line.End);
                var center0 = plan.AxisOrigin + plan.AxisDirection.ToVector() * a0;
                if (Math.Abs(r0 - r1) <= Tol) return SurfaceGeometry.FromCylinder(new CylinderSurface(center0, plan.AxisDirection, r0, plan.RadialDirection));
                if (Math.Abs(a0 - a1) <= Tol) return SurfaceGeometry.FromPlane(new PlaneSurface(center0, plan.AxisDirection, plan.RadialDirection));
                var slope = (r1 - r0) / (a1 - a0); var apex = plan.AxisOrigin + plan.AxisDirection.ToVector() * (a0 - r0 / slope);
                var coneAxis = slope > 0d ? plan.AxisDirection : Direction3D.Create(-plan.AxisDirection.ToVector());
                return SurfaceGeometry.FromCone(new ConeSurface(apex, coneAxis, Math.Atan(Math.Abs(slope)), plan.RadialDirection));
            }
            var (directrix, interval) = WorldCurve(curve, 0d, World);
            if (curve is LineArcCircularArc2D arc)
            {
                var centerRadius = Radius(arc.Center); var centerWorld = World(arc.Center, 0d);
                if (Math.Abs(centerRadius) <= Tol) return SurfaceGeometry.FromSphere(new SphereSurface(centerWorld, plan.AxisDirection, arc.Radius, plan.RadialDirection));
                var torusCenter = plan.AxisOrigin + plan.AxisDirection.ToVector() * Axial(arc.Center);
                return SurfaceGeometry.FromTorus(new TorusSurface(torusCenter, plan.AxisDirection, Math.Abs(centerRadius), arc.Radius, plan.RadialDirection));
            }
            return SurfaceGeometry.FromSurfaceOfRevolution(new SurfaceOfRevolutionSurface(directrix, plan.AxisOrigin, plan.AxisDirection,
                curve is LineArcEllipticArc2D ? interval : null));
        }
        bool SideSameSense(LineArcProfileCurve2D curve, SurfaceGeometry surface)
        {
            // For angular U and meridian V, the normal points outward for a
            // counterclockwise loop in (radius, axial). The profile's side
            // relative to the axis determines that winding.
            if (surface.Kind == SurfaceGeometryKind.SurfaceOfRevolution) return sideSign < 0;
            // A single section can contain an inward-facing arc as well, for
            // example the return along the inside of a bent wall.
            if (curve is LineArcCircularArc2D arc) return -sideSign * arc.SweepAngleRadians > 0;
            if (curve is not LineArcLineSegment2D line) return true;
            var dr = Radius(line.End) - Radius(line.Start); var da = Axial(line.End) - Axial(line.Start);
            var desired = plan.RadialDirection.ToVector() * da - plan.AxisDirection.ToVector() * dr;
            if (reflectedMeridian) desired = -desired;
            var carrier = surface.Kind switch
            {
                SurfaceGeometryKind.Cylinder => plan.RadialDirection.ToVector(),
                SurfaceGeometryKind.Plane => surface.Plane!.Value.Normal.ToVector(),
                SurfaceGeometryKind.Cone => surface.Cone!.Value.Normal(0d).ToVector(),
                _ => desired
            };
            return desired.Dot(carrier) >= 0d;
        }
    }

    private static bool TryEmitSphere(ResolvedRevolve revolve, RevolveBRepPlan plan,
        (double X, double Y, double Z) localAxisOrigin, double localDx, double localDy,
        out ResolvedProfileRevolveResult result)
    {
        result = default!;
        var segments = revolve.Profile.Loops[0].Segments;
        var arcSegments = segments.Where(segment => segment.Geometry is LineArcCircularArc2D).ToArray();
        if (segments.Count != 2 || arcSegments.Length != 1 || arcSegments[0].Geometry is not LineArcCircularArc2D arc || Math.Abs(Math.Abs(arc.SweepAngleRadians) - Math.PI) > Tol) return false;
        var arcSegment = arcSegments[0];
        var line = segments.Single(segment => segment != arcSegment).Geometry as LineArcLineSegment2D;
        if (line is null) return false;
        double Radius((double X, double Y) p) => localDx * (p.Y - localAxisOrigin.Y) - localDy * (p.X - localAxisOrigin.X);
        if (Math.Abs(Radius(arc.Center)) > Tol || Math.Abs(Radius(line.Start)) > Tol || Math.Abs(Radius(line.End)) > Tol) return false;
        var center = revolve.Profile.EffectiveConstructionPlane.ToWorld(arc.Center);
        var builder = new TopologyBuilder(); var face = builder.AddFace([]); var shell = builder.AddShell([face]); builder.AddBody([shell]);
        var geometry = new BrepGeometryStore(); geometry.AddSurface(new(1), SurfaceGeometry.FromSphere(new SphereSurface(center, plan.AxisDirection, arc.Radius, plan.RadialDirection)));
        var bindings = new BrepBindingModel(); bindings.AddFaceBinding(new(face, new(1)));
        var body = new BrepBody(builder.Model, geometry, bindings);
        result = new(body, plan, plan.Diagnostics.Concat(["revolve-sphere-analytic-carrier"]).ToArray(), new Dictionary<string, FaceId> { ["RevolvedSpan:" + arcSegment.Name] = face });
        return true;
    }

    private static ((double X, double Y)[] Points, bool Closed) CurveEndpoints(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => ([line.Start, line.End], false),
        LineArcCircularArc2D arc => ([(arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians), arc.Center.Y + arc.Radius * Math.Sin(arc.StartAngleRadians)), (arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians + arc.SweepAngleRadians), arc.Center.Y + arc.Radius * Math.Sin(arc.StartAngleRadians + arc.SweepAngleRadians))], false),
        LineArcEllipticArc2D ellipse => ([ellipse.Start, ellipse.End], false),
        LineArcCubicBezier2D cubic => ([cubic.Start, cubic.End], false),
        _ => ([], true)
    };
    private static (double X, double Y)[] Endpoints(LineArcProfileCurve2D curve) => CurveEndpoints(curve).Points;

    private static (CurveGeometry Curve, ParameterInterval Interval) WorldCurve(LineArcProfileCurve2D curve, double rotation,
        Func<(double X, double Y), double, Point3D> world) => curve switch
    {
        LineArcLineSegment2D line => Line(world(line.Start, rotation), world(line.End, rotation)),
        LineArcCircularArc2D arc => Arc(arc, rotation, world),
        LineArcEllipticArc2D ellipse => Ellipse(ellipse, rotation, world),
        LineArcCubicBezier2D cubic => (CurveGeometry.FromBSpline(new BSpline3Curve(3,
            [world(cubic.Start, rotation), world(cubic.Control1, rotation), world(cubic.Control2, rotation), world(cubic.End, rotation)],
            [4, 4], [0d, 1d], "UNSPECIFIED", false, false, "UNSPECIFIED")), new(0d, 1d)),
        _ => throw new NotSupportedException("Revolve requires a line, circular or elliptic arc, or admitted cubic Bézier.")
    };

    private static (CurveGeometry, ParameterInterval) Ellipse(LineArcEllipticArc2D arc, double rotation,
        Func<(double X, double Y), double, Point3D> world)
    {
        var e = arc.Ellipse;
        var center = world(e.Center, rotation);
        var x = Direction3D.Create(world(e.Evaluate(0), rotation) - center);
        var y = Direction3D.Create(world(e.Evaluate(Math.PI / 2), rotation) - center);
        var sense = Math.Sign(arc.SweepAngleRadians);
        var normal = Direction3D.Create(x.ToVector().Cross(y.ToVector()) * sense);
        var start = sense * arc.StartAngleRadians;
        if (start < 0) start += Math.Tau;
        return (CurveGeometry.FromEllipse(new Ellipse3Curve(center, normal, e.MajorRadius, e.MinorRadius, x)),
            new(start, start + Math.Abs(arc.SweepAngleRadians)));
    }

    private static (CurveGeometry, ParameterInterval) Line(Point3D start, Point3D end)
    {
        var delta = end - start; return (CurveGeometry.FromLine(new Line3Curve(start, Direction3D.Create(delta))), new(0d, delta.Length));
    }
    private static (CurveGeometry, ParameterInterval) Arc(LineArcCircularArc2D arc, double rotation, Func<(double X, double Y), double, Point3D> world)
    {
        var start2 = (arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians), arc.Center.Y + arc.Radius * Math.Sin(arc.StartAngleRadians));
        var mid2 = (arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians + Math.Sign(arc.SweepAngleRadians) * Math.PI / 2d), arc.Center.Y + arc.Radius * Math.Sin(arc.StartAngleRadians + Math.Sign(arc.SweepAngleRadians) * Math.PI / 2d));
        var center = world(arc.Center, rotation); var start = world(start2, rotation); var mid = world(mid2, rotation);
        // The signed quarter-turn already selects the arc's direction. The
        // parameter interval below is positive for either sense of traversal.
        var normal = Direction3D.Create((start - center).Cross(mid - center));
        var circle = new Circle3Curve(center, normal, arc.Radius, Direction3D.Create(start - center));
        return (CurveGeometry.FromCircle(circle), new(0d, Math.Abs(arc.SweepAngleRadians)));
    }

    private static Vector3D Rotate(Vector3D vector, Direction3D axis, double angle)
    {
        var k = axis.ToVector(); return vector * Math.Cos(angle) + k.Cross(vector) * Math.Sin(angle) + k * k.Dot(vector) * (1d - Math.Cos(angle));
    }

    private static FaceId AddFace(TopologyBuilder builder, IReadOnlyList<Use> uses)
    {
        var loop = builder.AllocateLoopId(); var coedges = uses.Select(_ => builder.AllocateCoedgeId()).ToArray();
        for (var i = 0; i < uses.Count; i++) builder.AddCoedge(new(coedges[i], uses[i].Edge, loop, coedges[(i + 1) % uses.Count], coedges[(i + uses.Count - 1) % uses.Count], uses[i].IsReversed));
        builder.AddLoop(new Loop(loop, coedges)); return builder.AddFace([loop]);
    }
    private static FaceId AddFaceWithLoops(TopologyBuilder builder, IReadOnlyList<IReadOnlyList<Use>> boundaries)
    {
        var loops = new List<LoopId>();
        foreach (var uses in boundaries)
        {
            var loop = builder.AllocateLoopId(); var coedges = uses.Select(_ => builder.AllocateCoedgeId()).ToArray();
            for (var i = 0; i < uses.Count; i++) builder.AddCoedge(new(coedges[i], uses[i].Edge, loop, coedges[(i + 1) % uses.Count], coedges[(i + uses.Count - 1) % uses.Count], uses[i].IsReversed));
            builder.AddLoop(new Loop(loop, coedges)); loops.Add(loop);
        }
        return builder.AddFace(loops);
    }
    /// <summary>A full revolution's planar annulus: the larger circle is the outer boundary, bound as such, whichever
    /// way the profile runs (a reader takes the face's side from its outer bound).</summary>
    private static FaceId AddAnnulus(TopologyBuilder builder, BrepBindingModel bindings, (Use Use, double Radius) a, (Use Use, double Radius) b)
    {
        var (outer, inner) = a.Radius >= b.Radius ? (a.Use, b.Use) : (b.Use, a.Use);
        var face = AddFaceWithLoops(builder, [[outer], [inner]]);
        var loops = builder.Model.GetFace(face).LoopIds;
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(face, loops[0], FaceBoundaryRole.Outer));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(face, loops[1], FaceBoundaryRole.Inner));
        return face;
    }
    private readonly record struct Use(EdgeId Edge, bool IsReversed)
    {
        public static Use Forward(EdgeId edge) => new(edge, false);
        public static Use Reversed(EdgeId edge) => new(edge, true);
    }
}
