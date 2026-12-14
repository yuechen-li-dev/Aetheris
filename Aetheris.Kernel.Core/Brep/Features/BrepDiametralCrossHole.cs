using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>
/// Constructive solid-cylinder cross-drill. Build supplies the centered case. The host seam is relocated
/// to the equidistant clear sector between openings; the cutter seam has two
/// face-local UV uses on one geometric edge. Each opening is two half-branch
/// edges because strict preflight does not admit a non-conic self-loop edge.
/// </summary>
public static class BrepDiametralCrossHole
{
    public static KernelResult<BrepBody> Build(
        CylinderSurface stock, double length, Direction3D cutterAxis,
        double cutterRadius, double axialPosition,
        ToleranceContext? tolerance = null)
    {
        var tol = tolerance ?? ToleranceContext.Default;
        if (!double.IsFinite(length) || length <= 0d || !double.IsFinite(cutterRadius) || cutterRadius <= 0d
            || !double.IsFinite(axialPosition))
            return Failure("Length, cutter radius and axial position must be finite; length and radius must be positive.",
                "Brep.CrossHole.InvalidDimension");
        if (axialPosition - cutterRadius <= tol.Linear || length - axialPosition - cutterRadius <= tol.Linear)
            return Failure("The entire cross-hole must clear both stock ends.", "Brep.CrossHole.EndCollision");

        var z = stock.Axis.ToVector();
        var x = cutterAxis.ToVector();
        if (double.Abs(z.Dot(x)) > tol.Angular)
            return Failure("Cutter axis must be perpendicular to the stock axis.", "Brep.CrossHole.ObliqueAxis");
        var seamDirection = Direction3D.Create(z.Cross(x));
        var bottom = stock.Origin;
        var center = bottom + z * axialPosition;
        var host = new CylinderSurface(bottom, stock.Axis, stock.Radius, seamDirection);
        var tool = new CylinderSurface(center, cutterAxis, cutterRadius, seamDirection);
        var full = new ParameterInterval(0d, 2d * double.Pi);
        var positive = CylinderCylinderIntersectionCurve.Create(host, tool, center,
            CylinderIntersectionBranch.PositiveCutterAxis, full, tolerance: tol);
        if (!positive.IsSuccess) return KernelResult<BrepBody>.Failure(positive.Diagnostics);
        var negative = CylinderCylinderIntersectionCurve.Create(host, tool, center,
            CylinderIntersectionBranch.NegativeCutterAxis, full, tolerance: tol);
        if (!negative.IsSuccess) return KernelResult<BrepBody>.Failure(negative.Diagnostics);
        var positiveEdge = CylinderIntersectionCurveRealizer.Realize(positive.Value, tol);
        if (!positiveEdge.IsSuccess) return KernelResult<BrepBody>.Failure(positiveEdge.Diagnostics);
        var negativeEdge = CylinderIntersectionCurveRealizer.Realize(negative.Value, tol);
        if (!negativeEdge.IsSuccess) return KernelResult<BrepBody>.Failure(negativeEdge.Diagnostics);
        var positiveUv = CylinderIntersectionPcurveRealizer.Realize(positiveEdge.Value, tol);
        if (!positiveUv.IsSuccess) return KernelResult<BrepBody>.Failure(positiveUv.Diagnostics);
        var negativeUv = CylinderIntersectionPcurveRealizer.Realize(negativeEdge.Value, tol);
        if (!negativeUv.IsSuccess) return KernelResult<BrepBody>.Failure(negativeUv.Diagnostics);

        return Apply(PrepareStock(host, length), positiveUv.Value, negativeUv.Value, tol);
    }

    // Only this single-wall stock is admitted. Its seam lies midway between
    // openings, so neither cap nor the outer boundary participates in the edit.
    internal sealed record StockRegion(BrepBody Body, FaceId Wall, CylinderSurface Host, double Length);

    internal static StockRegion PrepareStock(CylinderSurface host, double length)
    {
        var bottom = host.Origin;
        var z = host.Axis.ToVector();
        var top = bottom + z * length;
        var seamDirection = host.XAxis;
        var y = seamDirection.ToVector();
        var full = new ParameterInterval(0d, double.Tau);
        var builder = new TopologyBuilder();
        var points = new Dictionary<VertexId, Point3D>();
        VertexId Vertex(Point3D point)
        {
            var id = builder.AddVertex();
            points.Add(id, point);
            return id;
        }
        var bottomSeamVertex = Vertex(bottom + y * host.Radius);
        var topSeamVertex = Vertex(top + y * host.Radius);
        var hostSeam = builder.AddEdge(bottomSeamVertex, topSeamVertex);
        var bottomRim = builder.AddEdge(bottomSeamVertex, bottomSeamVertex);
        var topRim = builder.AddEdge(topSeamVertex, topSeamVertex);

        var hostOuter = AddLoop(builder, [new(hostSeam, true), new(bottomRim), new(hostSeam), new(topRim, true)]);
        var hostFace = builder.AddFace([hostOuter.Id]);
        var bottomCap = AddLoop(builder, [new(bottomRim, true)]);
        var bottomFace = builder.AddFace([bottomCap.Id]);
        var topCap = AddLoop(builder, [new(topRim)]);
        var topFace = builder.AddFace([topCap.Id]);
        builder.AddBody([builder.AddShell([hostFace, bottomFace, topFace])]);

        var geometry = new BrepGeometryStore();
        geometry.AddCurve(new CurveGeometryId(1), CurveGeometry.FromLine(new Line3Curve(points[bottomSeamVertex], host.Axis)));
        geometry.AddCurve(new CurveGeometryId(2), CurveGeometry.FromCircle(new Circle3Curve(bottom, host.Axis, host.Radius, seamDirection)));
        geometry.AddCurve(new CurveGeometryId(3), CurveGeometry.FromCircle(new Circle3Curve(top, host.Axis, host.Radius, seamDirection)));
        geometry.AddSurface(new SurfaceGeometryId(1), SurfaceGeometry.FromCylinder(host));
        geometry.AddSurface(new SurfaceGeometryId(2), SurfaceGeometry.FromPlane(new PlaneSurface(bottom, Direction3D.Create(-z), seamDirection)));
        geometry.AddSurface(new SurfaceGeometryId(3), SurfaceGeometry.FromPlane(new PlaneSurface(top, host.Axis, seamDirection)));
        var bindings = new BrepBindingModel();
        bindings.AddEdgeBinding(new EdgeGeometryBinding(hostSeam, new CurveGeometryId(1), new ParameterInterval(0d, length)));
        bindings.AddEdgeBinding(new EdgeGeometryBinding(bottomRim, new CurveGeometryId(2), full));
        bindings.AddEdgeBinding(new EdgeGeometryBinding(topRim, new CurveGeometryId(3), full));
        bindings.AddFaceBinding(new FaceGeometryBinding(hostFace, new SurfaceGeometryId(1)));
        bindings.AddFaceBinding(new FaceGeometryBinding(bottomFace, new SurfaceGeometryId(2)));
        bindings.AddFaceBinding(new FaceGeometryBinding(topFace, new SurfaceGeometryId(3)));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(hostFace, hostOuter.Id, FaceBoundaryRole.Outer));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(bottomFace, bottomCap.Id, FaceBoundaryRole.Outer));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(topFace, topCap.Id, FaceBoundaryRole.Outer));
        void Bind(CoedgeId id, FaceId face, SurfaceGeometryId surface, PcurveGeometry pcurve)
            => bindings.AddPcurveBinding(new CoedgePcurveBinding(id, face, surface, pcurve));

        Bind(hostOuter.Coedges[0], hostFace, new(1), PcurveGeometry.Line(new(0d, length), new(0d, 0d), new(0d, length)));
        Bind(hostOuter.Coedges[1], hostFace, new(1), PcurveGeometry.Line(full, new(0d, 0d), new(double.Tau, 0d)));
        Bind(hostOuter.Coedges[2], hostFace, new(1), PcurveGeometry.Line(new(0d, length), new(double.Tau, 0d), new(double.Tau, length)));
        Bind(hostOuter.Coedges[3], hostFace, new(1), PcurveGeometry.Line(full, new(0d, length), new(double.Tau, length)));
        Bind(bottomCap.Coedges[0], bottomFace, new SurfaceGeometryId(2), PcurveGeometry.Circle(full, new(0d, 0d), host.Radius, -host.Radius));
        Bind(topCap.Coedges[0], topFace, new SurfaceGeometryId(3), PcurveGeometry.Circle(full, new(0d, 0d), host.Radius, host.Radius));

        return new(new BrepBody(builder.Model, geometry, bindings, points), hostFace, host, length);
    }

    internal static KernelResult<BrepBody> Apply(StockRegion region, QualifiedCylinderIntersectionPcurves positive,
        QualifiedCylinderIntersectionPcurves negative, ToleranceContext tol)
    {
        var a = positive.Edge.Authority;
        var b = negative.Edge.Authority;
        var host = region.Host;
        var x = a.Tool.Axis.ToVector();
        var seam = Direction3D.Create(a.Host.Axis.ToVector().Cross(x));
        var tool = new CylinderSurface(a.Tool.Origin, a.Tool.Axis, a.Tool.Radius, seam);
        var axial = (a.Center - host.Origin).Dot(host.Axis.ToVector());
        if (a.Branch != CylinderIntersectionBranch.PositiveCutterAxis || b.Branch != CylinderIntersectionBranch.NegativeCutterAxis ||
            a.Host != b.Host || a.Tool != b.Tool || a.Center != b.Center || a.Offset != b.Offset ||
            a.Domain != new ParameterInterval(0, double.Tau) || b.Domain != a.Domain ||
            host.Origin != a.Host.Origin || host.Radius != a.Host.Radius || host.Axis != a.Host.Axis ||
            (host.XAxis.ToVector() - seam.ToVector()).Length > tol.Angular)
            return Failure("Expected opposite full branches on the selected cylinder.", "Brep.CrossHole.RegionMismatch");
        if (host.Radius - double.Abs(a.Offset) - tool.Radius <= tol.Linear)
            return Failure("Keep the bore clear of side contact.", "Brep.CrossHole.SideCollision");
        if (axial - tool.Radius <= tol.Linear || region.Length - axial - tool.Radius <= tol.Linear)
            return Failure("The entire cross-hole must clear both stock ends.", "Brep.CrossHole.EndCollision");
        if (new[] { positive, negative }.Any(p => !(p.HostEdgeMismatchBoundMm <= tol.Linear && p.ToolEdgeMismatchBoundMm <= tol.Linear)))
            return Failure("The intersection exceeds the region tolerance.", "Brep.CrossHole.TraceTolerance");

        // Move U only. The same physical curve, knots and V coordinates survive
        // the change from the discovery charts to the two cut-open charts.
        var angle = double.Asin((a.Offset + tool.Radius) / host.Radius);
        var posHost = ShiftU(positive.Host, 1.5 * double.Pi + angle);
        var negHost = ShiftU(negative.Host, 0.5 * double.Pi - angle);
        var posTool = ShiftU(positive.Tool, 0);
        var negTool = ShiftU(negative.Tool, 0);
        var first = new ParameterInterval(0d, double.Pi);
        var second = new ParameterInterval(double.Pi, double.Tau);
        var stock = region.Body;
        var hostFace = region.Wall;
        var topology = new TopologyModel();
        var geometry = stock.Geometry.Clone();
        var bindings = stock.Bindings.Clone();
        var points = new Dictionary<VertexId, Point3D>();
        foreach (var vertex in stock.Topology.Vertices)
        {
            topology.AddVertex(vertex);
            if (!stock.TryGetVertexPoint(vertex.Id, out var point))
                return Failure("Missing stock vertex.", "Brep.CrossHole.RegionMismatch");
            points.Add(vertex.Id, point);
        }
        foreach (var edge in stock.Topology.Edges) topology.AddEdge(edge);
        foreach (var use in stock.Topology.Coedges) topology.AddCoedge(use);
        foreach (var loop in stock.Topology.Loops) topology.AddLoop(loop);
        var vertexOffset = points.Keys.Max(v => v.Value);
        var edgeOffset = topology.Edges.Max(e => e.Id.Value);
        var loopOffset = topology.Loops.Max(l => l.Id.Value);
        var useOffset = topology.Coedges.Max(c => c.Id.Value);
        VertexId Vertex(Point3D point)
        {
            var id = new VertexId(++vertexOffset);
            topology.AddVertex(new(id));
            points.Add(id, point);
            return id;
        }
        EdgeId Edge(VertexId from, VertexId to)
        {
            var id = new EdgeId(++edgeOffset);
            topology.AddEdge(new(id, from, to));
            return id;
        }
        (LoopId Id, CoedgeId[] Coedges) Loop(params Use[] uses)
        {
            var loop = new LoopId(++loopOffset);
            var ids = uses.Select(_ => new CoedgeId(++useOffset)).ToArray();
            for (var i = 0; i < ids.Length; i++)
                topology.AddCoedge(new(ids[i], uses[i].Edge, loop, ids[(i + 1) % ids.Length],
                    ids[(i + ids.Length - 1) % ids.Length], uses[i].Reversed));
            topology.AddLoop(new(loop, ids));
            return (loop, ids);
        }

        var pos0 = Vertex(a.Evaluate(0d));
        var posPi = Vertex(a.Evaluate(double.Pi));
        var neg0 = Vertex(b.Evaluate(0d));
        var negPi = Vertex(b.Evaluate(double.Pi));

        var posFirst = Edge(pos0, posPi);
        var posSecond = Edge(posPi, pos0);
        var negFirst = Edge(neg0, negPi);
        var negSecond = Edge(negPi, neg0);
        var toolSeam = Edge(pos0, neg0);

        var hostPositiveOpening = Loop([new(posSecond, true), new(posFirst, true)]);
        var hostNegativeOpening = Loop([new(negFirst), new(negSecond)]);
        var wall = Loop([new(posFirst), new(posSecond), new(toolSeam),
            new(negSecond, true), new(negFirst, true), new(toolSeam, true)]);

        foreach (var face in stock.Topology.Faces)
            topology.AddFace(face.Id == hostFace
                ? face with { LoopIds = [.. face.LoopIds, hostPositiveOpening.Id, hostNegativeOpening.Id] } : face);
        var wallFace = new FaceId(stock.Topology.Faces.Max(f => f.Id.Value) + 1);
        topology.AddFace(new(wallFace, [wall.Id]));
        var shell = stock.Topology.Shells.Single();
        topology.AddShell(shell with { FaceIds = [.. shell.FaceIds, wallFace] });
        topology.AddBody(stock.Topology.Bodies.Single());

        var lastCurve = geometry.Curves.Max(c => c.Key.Value);
        var posCurve = new CurveGeometryId(++lastCurve);
        var negCurve = new CurveGeometryId(++lastCurve);
        var seamCurve = new CurveGeometryId(++lastCurve);
        var hostSurface = bindings.GetFaceBinding(hostFace).SurfaceGeometryId;
        var wallSurface = new SurfaceGeometryId(geometry.Surfaces.Max(s => s.Key.Value) + 1);
        geometry.AddCurve(posCurve, CurveGeometry.FromCertifiedIntersection(positive.Edge));
        geometry.AddCurve(negCurve, CurveGeometry.FromCertifiedIntersection(negative.Edge));
        var seamLength = (points[neg0] - points[pos0]).Length;
        geometry.AddCurve(seamCurve, CurveGeometry.FromLine(new Line3Curve(points[pos0], Direction3D.Create(points[neg0] - points[pos0]))));
        geometry.AddSurface(wallSurface, SurfaceGeometry.FromCylinder(tool));

        bindings.AddEdgeBinding(new EdgeGeometryBinding(posFirst, posCurve, first));
        bindings.AddEdgeBinding(new EdgeGeometryBinding(posSecond, posCurve, second));
        bindings.AddEdgeBinding(new EdgeGeometryBinding(negFirst, negCurve, first));
        bindings.AddEdgeBinding(new EdgeGeometryBinding(negSecond, negCurve, second));
        bindings.AddEdgeBinding(new EdgeGeometryBinding(toolSeam, seamCurve, new ParameterInterval(0d, seamLength)));
        bindings.AddFaceBinding(new FaceGeometryBinding(wallFace, wallSurface, IsAlignedWithSurface: false));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(hostFace, hostPositiveOpening.Id, FaceBoundaryRole.Inner));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(hostFace, hostNegativeOpening.Id, FaceBoundaryRole.Inner));
        bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(wallFace, wall.Id, FaceBoundaryRole.Outer));

        void Bind(CoedgeId id, FaceId face, SurfaceGeometryId surface, PcurveGeometry pcurve)
            => bindings.AddPcurveBinding(new CoedgePcurveBinding(id, face, surface, pcurve));
        Bind(hostPositiveOpening.Coedges[0], hostFace, hostSurface, PcurveGeometry.Polynomial(second, posHost));
        Bind(hostPositiveOpening.Coedges[1], hostFace, hostSurface, PcurveGeometry.Polynomial(first, posHost));
        Bind(hostNegativeOpening.Coedges[0], hostFace, hostSurface, PcurveGeometry.Polynomial(first, negHost));
        Bind(hostNegativeOpening.Coedges[1], hostFace, hostSurface, PcurveGeometry.Polynomial(second, negHost));
        Bind(wall.Coedges[0], wallFace, wallSurface, PcurveGeometry.Polynomial(first, posTool));
        Bind(wall.Coedges[1], wallFace, wallSurface, PcurveGeometry.Polynomial(second, posTool));
        Bind(wall.Coedges[2], wallFace, wallSurface, PcurveGeometry.Line(new ParameterInterval(0d, seamLength), new(2d * double.Pi, (points[pos0] - tool.Origin).Dot(x)), new(2d * double.Pi, (points[neg0] - tool.Origin).Dot(x))));
        Bind(wall.Coedges[3], wallFace, wallSurface, PcurveGeometry.Polynomial(second, negTool));
        Bind(wall.Coedges[4], wallFace, wallSurface, PcurveGeometry.Polynomial(first, negTool));
        Bind(wall.Coedges[5], wallFace, wallSurface, PcurveGeometry.Line(new ParameterInterval(0d, seamLength), new(0d, (points[pos0] - tool.Origin).Dot(x)), new(0d, (points[neg0] - tool.Origin).Dot(x))));

        var body = new BrepBody(topology, geometry, bindings, points);
        var topologyValidation = TopologyGraphValidator.Validate(topology);
        if (!topologyValidation.IsSuccess) return KernelResult<BrepBody>.Failure(topologyValidation.Diagnostics);
        if (topology.Coedges.GroupBy(c => c.EdgeId).Any(g => g.Count() != 2 || g.First().IsReversed == g.Last().IsReversed))
            return Failure("Each boundary edge needs two opposite uses.", "Brep.CrossHole.EdgePairing");
        var bindingValidation = BrepBindingValidator.Validate(body, requireAllEdgeAndFaceBindings: true);
        if (!bindingValidation.IsSuccess) return KernelResult<BrepBody>.Failure(bindingValidation.Diagnostics);
        var pcurveValidation = BrepPcurveValidator.Validate(body, tol.Linear, requireEveryCoedge: true, samples: 129);
        if (!pcurveValidation.IsValid)
            return Failure(string.Join("; ", pcurveValidation.Diagnostics), "Brep.CrossHole.PcurveValidation");
        var preflight = BrepExportPreflight.Validate(body);
        if (!preflight.IsValid)
            return Failure(string.Join("; ", preflight.Diagnostics.Where(d => d.Severity == BrepExportPreflightSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")), "Brep.CrossHole.Preflight");
        return KernelResult<BrepBody>.Success(body);
    }

    private static BSpline3Curve ShiftU(BSpline3Curve curve, double start)
    {
        var shift = start - curve.ControlPoints[0].X;
        if (shift == 0) return curve;
        return new(curve.Degree, curve.ControlPoints.Select(p => new Point3D(p.X + shift, p.Y, p.Z)).ToArray(),
            curve.KnotMultiplicities, curve.KnotValues, curve.CurveForm, curve.ClosedCurve, curve.SelfIntersect, curve.KnotSpec);
    }

    private static (LoopId Id, CoedgeId[] Coedges) AddLoop(TopologyBuilder builder, IReadOnlyList<Use> uses)
    {
        var loop = builder.AllocateLoopId();
        var coedges = uses.Select(_ => builder.AllocateCoedgeId()).ToArray();
        for (var i = 0; i < uses.Count; i++)
            builder.AddCoedge(new Coedge(coedges[i], uses[i].Edge, loop,
                coedges[(i + 1) % uses.Count], coedges[(i + uses.Count - 1) % uses.Count], uses[i].Reversed));
        builder.AddLoop(new Loop(loop, coedges));
        return (loop, coedges);
    }

    private static KernelResult<BrepBody> Failure(string message, string source)
        => KernelResult<BrepBody>.Failure([
            new KernelDiagnostic(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, message, source)]);

    private readonly record struct Use(EdgeId Edge, bool Reversed = false);
}
