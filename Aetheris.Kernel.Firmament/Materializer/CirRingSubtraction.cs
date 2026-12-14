using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// Experimental subtraction on a ring torus. Only closed regular traces whose
/// footprints fit a single torus chart are admitted. Keep this opt-in until
/// sampled continuation can certify complete trim coverage.
/// </summary>
internal static class CirRingSubtraction
{
    internal static KernelResult<BrepBody> Build(SdfSubtractNode root)
    {
        if (!RestrictedCylinderTrace.IsCylinder(root.Right))
            return Reject("Expected a cylindrical cutter.");
        var source = SourceSurfaceExtractor.Extract(root.Right).Descriptors.SingleOrDefault(s => s.Family == SurfacePatchFamily.Cylindrical);
        if (source is null) return Reject("A rigid cylinder wall is required.");
        var field = SurfaceRestrictedFieldFactory.ForSubtractSource(root, source, SubtractOperandSide.Right);
        var search = RestrictedFieldDiscovery.Discover(field, 8);
        // Continuation orients all branches with positive field on the left.
        // The surviving cutter faces are reversed and use that traversal.
        var trace = CirNumericalRingTrace.Trace(search, out var pair, useAxialShortcut: false);
        if (pair is null || (!trace.IsSuccess && trace.Classification != SurfaceIntersectionClassification.NoIntersection))
            return Reject(string.Join(", ", trace.Diagnostics));

        var (wall, height, ring) = pair;
        var axis = wall.Axis.ToVector();
        var center = (ring.Center - wall.Origin).Dot(axis);
        var extent = ring.MajorRadius * axis.Cross(ring.Axis.ToVector()).Length + ring.MinorRadius;
        if (double.Min(center, height - center) <= extent + Clearance)
            return Reject("Extend the cylinder beyond both ends of the projected torus.");
        if (trace.Branches.Count == 0)
        {
            // Interval exclusion on the wall alone cannot distinguish a miss
            // from a cutter enclosing the entire solid.
            var delta = ring.Evaluate(0, 0) - wall.Origin;
            if ((delta - axis * delta.Dot(axis)).Length <= wall.Radius + Clearance)
                return Reject("The cutter encloses the stock.");
        }
        return Assemble(ring, wall, trace.Branches);
    }

    private const double Clearance = 1e-6;

    private static KernelResult<BrepBody> Reject(string message) => KernelResult<BrepBody>.Failure(
        [new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, "cir-ring-subtraction")]);

    private record Use(EdgeId Edge, PcurveGeometry Uv, bool Reverse = false);
    private record Rim(VertexId Anchor, double Height, int Winding, Use[] Uses);
    private static KernelResult<BrepBody> Assemble(TorusSurface ring, CylinderSurface wall, IReadOnlyList<SurfaceIntersectionBranch> loops)
    {
        var graph = new TopologyBuilder();
        var geometry = new BrepGeometryStore();
        var bindings = new BrepBindingModel();
        var points = new Dictionary<VertexId, Point3D>();
        var faces = new List<FaceId>();
        VertexId Vertex(Point3D p)
        {
            var id = graph.AddVertex();
            points.Add(id, p);
            return id;
        }
        EdgeId Edge(VertexId a, VertexId b, CurveGeometry curve, ParameterInterval domain)
        {
            var id = graph.AddEdge(a, b);
            var cid = new CurveGeometryId(id.Value);
            geometry.AddCurve(cid, curve);
            bindings.AddEdgeBinding(new(id, cid, domain));
            return id;
        }
        void Face(SurfaceGeometry surface, bool aligned, List<Use[]> contours)
        {
            var sid = new SurfaceGeometryId(faces.Count + 1);
            geometry.AddSurface(sid, surface);
            var lids = contours.Select(_ => graph.AllocateLoopId()).ToArray();
            var face = graph.AddFace(lids);
            faces.Add(face);
            bindings.AddFaceBinding(new(face, sid, IsAlignedWithSurface: aligned));
            for (int i = 0; i < contours.Count; i++)
            {
                var loop = lids[i];
                var uses = contours[i];
                var ids = uses.Select(_ => graph.AllocateCoedgeId()).ToArray();
                for (int j = 0; j < ids.Length; j++)
                {
                    graph.AddCoedge(new(ids[j], uses[j].Edge, loop, ids[(j + 1) % ids.Length],
                        ids[(j + ids.Length - 1) % ids.Length], uses[j].Reverse));
                    bindings.AddPcurveBinding(new(ids[j], face, sid, uses[j].Uv));
                }
                graph.AddLoop(new Loop(loop, ids));
                bindings.AddFaceBoundaryRoleBinding(new(face, loop, i == 0 ? FaceBoundaryRole.Outer : FaceBoundaryRole.Inner));
            }
        }

        const double tau = double.Tau;
        var circle = new ParameterInterval(0, tau);
        if (ClearCut(loops, p => p.X) is not { } u || ClearCut(loops, p => p.Y) is not { } v)
            return Reject("The openings need a split torus chart.");
        // Two analytic seams, four uses in the fundamental rectangle.
        var corner = ring.Evaluate(u, v);
        var radialDistance = (corner - wall.Origin).Cross(wall.Axis.ToVector()).Length;
        if (radialDistance <= wall.Radius + Clearance) return Reject("The proposed torus seam is inside the cutter.");
        var origin = Vertex(corner);
        var axis = ring.Axis.ToVector();
        var radial = ring.XAxis.ToVector() * double.Cos(u) + ring.YAxis.ToVector() * double.Sin(u);
        var major = Edge(origin, origin, CurveGeometry.FromCircle(new(ring.Center + axis * (ring.MinorRadius * double.Sin(v)),
            ring.Axis, ring.MajorRadius + ring.MinorRadius * double.Cos(v), Direction3D.Create(radial))), circle);
        var center = ring.Center + radial * ring.MajorRadius;
        var minor = Edge(origin, origin, CurveGeometry.FromCircle(new(center, Direction3D.Create(radial.Cross(axis)),
            ring.MinorRadius, Direction3D.Create(corner - center))), circle);
        var stock = new List<Use[]>();
        stock.Add([
            new(major, PcurveGeometry.Line(circle, new(u, v), new(u + tau, v))),
            new(minor, PcurveGeometry.Line(circle, new(u + tau, v), new(u + tau, v + tau))),
            new(major, PcurveGeometry.Line(circle, new(u, v + tau), new(u + tau, v + tau)), true),
            new(minor, PcurveGeometry.Line(circle, new(u, v), new(u, v + tau)), true)
        ]);

        var rims = new List<Rim>();
        // Split each winding rim at a shared generator away from its
        // spline endpoint. Disk patches only need two non-self-loop edges.
        var seam = Enumerable.Range(0, 64).Select(i => i * tau / 64).MaxBy(t =>
            loops.Select(branch => double.Abs(System.Math.IEEERemainder(branch.PcurveOnA.Evaluate(0).U - t, tau))).DefaultIfEmpty(1).Min());
        foreach (var branch in loops)
        {
            var end = branch.CurveDomain.End;
            var curve = branch.Curve3D.BSpline3!.Value;
            var a = branch.PcurveOnA;
            var b = branch.PcurveOnB;
            var first = a.Evaluate(0);
            var wind = (int)double.Round((a.Evaluate(end).U - first.U) / tau);
            if (double.Abs(wind) > 1 || SignedArea(b.PolynomialCurve!.Value) <= 0 ||
                (wind == 0 && SignedArea(a.PolynomialCurve!.Value) >= 0))
                return Reject("Unsupported opening orientation or cylinder winding.");
            var mid = end / 2;
            if (wind != 0)
            {
                var controls = a.PolynomialCurve!.Value.ControlPoints;
                if (controls.Zip(controls.Skip(1)).Any(p => (p.Second.X - p.First.X) * wind < -1e-10))
                    return Reject("A winding rim turns back across the cylinder chart.");
                var goal = seam + tau * double.Round((first.U + wind * double.Pi - seam) / tau);
                if (double.Abs(goal - first.U) < 1e-6 || double.Abs(goal - a.Evaluate(end).U) < 1e-6)
                    return Reject("The cylinder seam is too close to a spline end.");
                double lo = 0, hi = end;
                for (int i = 0; i < 52; i++)
                {
                    mid = (lo + hi) / 2;
                    if ((a.Evaluate(mid).U - goal) * wind < 0) lo = mid;
                    else hi = mid;
                }
            }
            var split = a.Evaluate(mid);
            var startVertex = Vertex(curve.Evaluate(0));
            var splitVertex = Vertex(curve.Evaluate(mid));
            var left = new ParameterInterval(0, mid);
            var right = new ParameterInterval(mid, end);
            var e1 = Edge(startVertex, splitVertex, branch.Curve3D, left);
            var e2 = Edge(splitVertex, startVertex, branch.Curve3D, right);
            var start = b.Evaluate(0);
            var host = b.Translated(tau * double.Ceiling((u - start.U) / tau), tau * double.Ceiling((v - start.V) / tau));
            stock.Add([new(e2, PcurveGeometry.Polynomial(right, host.PolynomialCurve!.Value), true),
                new(e1, PcurveGeometry.Polynomial(left, host.PolynomialCurve!.Value), true)]);
            var shift = wind == 0 ? 0 : tau * double.Round((seam + (wind < 0 ? tau : 0) - split.U) / tau);
            rims.Add(new(splitVertex, split.V, wind, [
                new(e2, PcurveGeometry.Polynomial(right, a.PolynomialCurve!.Value).Translated(shift, 0)),
                new(e1, PcurveGeometry.Polynomial(left, a.PolynomialCurve!.Value).Translated(shift + wind * tau, 0))]));
        }
        Face(SurfaceGeometry.FromTorus(ring), true, stock);
        foreach (var disk in rims.Where(r => r.Winding == 0)) Face(SurfaceGeometry.FromCylinder(wall), false, [disk.Uses]);
        foreach (var pair in rims.Where(r => r.Winding != 0).OrderBy(r => r.Height).Chunk(2))
        {
            if (pair.Length != 2 || pair[0].Winding != -1 || pair[1].Winding != 1) return Reject("Winding rims must pair into oriented cylinder bands.");
            var low = pair[0];
            var high = pair[1];
            if (high.Height - low.Height <= Clearance) return Reject("No material between winding rims.");
            var interval = new ParameterInterval(0, high.Height - low.Height);
            var line = Edge(low.Anchor, high.Anchor, CurveGeometry.FromLine(new(points[low.Anchor], wall.Axis)), interval);
            Use Along(double angle, bool reverse) => new(line, PcurveGeometry.Line(interval, new(angle, low.Height), new(angle, high.Height)), reverse);
            Face(SurfaceGeometry.FromCylinder(wall), false, [[.. low.Uses, Along(seam, false), .. high.Uses, Along(seam + tau, true)]]);
        }
        graph.AddBody([graph.AddShell(faces)]);
        var body = new BrepBody(graph.Model, geometry, bindings, points);
        var topology = TopologyGraphValidator.Validate(graph.Model);
        if (!topology.IsSuccess) return KernelResult<BrepBody>.Failure(topology.Diagnostics);
        if (graph.Model.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2 || g.First().IsReversed == g.Last().IsReversed))
            return Reject("Every edge must have two opposite uses.");
        var bound = BrepBindingValidator.Validate(body, requireAllEdgeAndFaceBindings: true);
        if (!bound.IsSuccess) return KernelResult<BrepBody>.Failure(bound.Diagnostics);
        var lifts = BrepPcurveValidator.Validate(body, Clearance, requireEveryCoedge: true, samples: 129);
        if (!lifts.IsValid) return Reject(string.Join("; ", lifts.Diagnostics));
        var preflight = BrepExportPreflight.Validate(body);
        if (!preflight.IsValid)
            return Reject(string.Join("; ", preflight.Diagnostics.Where(d => d.Severity == BrepExportPreflightSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")));
        return KernelResult<BrepBody>.Success(body);
    }

    // Move whole loops across the periodic cuts. Control hulls conservatively
    // bound the polynomial traces between samples in each angular coordinate.
    private static double? ClearCut(IReadOnlyList<SurfaceIntersectionBranch> loops, Func<Point3D, double> angle)
    {
        if (loops.Count == 0) return 0;
        var intervals = new List<(double Lo, double Hi)>();
        foreach (var branch in loops)
        {
            var controls = branch.PcurveOnB.PolynomialCurve!.Value.ControlPoints;
            var start = controls.Min(angle);
            var length = controls.Max(angle) - start;
            if (length >= double.Tau) return null;
            var lo = start - double.Tau * double.Floor(start / double.Tau);
            intervals.Add((lo, lo + length));
            intervals.Add((lo + double.Tau, lo + length + double.Tau));
        }
        var end = double.NegativeInfinity;
        var best = 2e-6;
        double? result = null;
        foreach (var (lo, hi) in intervals.OrderBy(i => i.Lo))
        {
            if (double.IsFinite(end) && lo - end > best)
            {
                best = lo - end;
                result = (lo + end) / 2 % double.Tau;
            }
            end = double.Max(end, hi);
        }
        return result;
    }

    private static double SignedArea(BSpline3Curve curve)
    {
        var points = curve.ControlPoints;
        var area = 0d;
        for (var i = 1; i < points.Count; i++)
            area += points[i - 1].X * points[i].Y - points[i].X * points[i - 1].Y;
        return area / 2;
    }
}
