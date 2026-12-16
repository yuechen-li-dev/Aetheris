using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Interchange;

/// <summary>
/// Converts a <see cref="BrepBody"/> to <see cref="BrepColumns"/> and back.
/// Entities keep their kernel ids and their enumeration order, because STEP
/// export walks the stores in insertion order. Optional ids use -1 for absent.
/// Geometry records are streams of ints, doubles and strings read back by kind;
/// the layout of each kind is fixed by format version 1.
/// </summary>
public static class BrepColumnCodec
{
    public const string FormatVersion = "1.0";

    public static BrepColumns Encode(BrepBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        Refuse(body.FaceOrientationReport is null, "faceOrientationReport");
        Refuse(body.PcurveRecoveryReport is null, "pcurveRecoveryReport");
        Refuse(body.ImportQualification is null, "importQualification");
        var c = new BrepColumns();
        var t = body.Topology;

        var vertices = t.Vertices.ToArray();
        c.Set("vertexIds", vertices.Select(v => v.Id.Value).ToArray());
        c.Set("vertexHasPoint", vertices.Select(v => body.TryGetVertexPoint(v.Id, out _) ? 1 : 0).ToArray());
        c.Set("vertexPoints", vertices.SelectMany(v => body.TryGetVertexPoint(v.Id, out var p) ? new[] { p.X, p.Y, p.Z } : [0d, 0d, 0d]).ToArray());

        var edges = t.Edges.ToArray();
        c.Set("edgeIds", edges.Select(e => e.Id.Value).ToArray());
        c.Set("edgeVertices", edges.SelectMany(e => new[] { e.StartVertexId.Value, e.EndVertexId.Value }).ToArray());

        var coedges = t.Coedges.ToArray();
        c.Set("coedgeIds", coedges.Select(x => x.Id.Value).ToArray());
        c.Set("coedgeLinks", coedges.SelectMany(x => new[] { x.EdgeId.Value, x.LoopId.Value, x.NextCoedgeId.Value, x.PrevCoedgeId.Value, x.IsReversed ? 1 : 0 }).ToArray());

        var loops = t.Loops.ToArray();
        c.Set("loopIds", loops.Select(l => l.Id.Value).ToArray());
        c.Set("loopVertex", loops.Select(l => l.VertexLoopVertexId?.Value ?? -1).ToArray());
        Lists(c, "loopCoedge", loops.Select(l => l.CoedgeIds.Select(id => id.Value)));

        var faces = t.Faces.ToArray();
        c.Set("faceIds", faces.Select(f => f.Id.Value).ToArray());
        Lists(c, "faceLoop", faces.Select(f => f.LoopIds.Select(id => id.Value)));

        var shells = t.Shells.ToArray();
        c.Set("shellIds", shells.Select(s => s.Id.Value).ToArray());
        Lists(c, "shellFace", shells.Select(s => s.FaceIds.Select(id => id.Value)));

        var bodies = t.Bodies.ToArray();
        c.Set("bodyIds", bodies.Select(b => b.Id.Value).ToArray());
        Lists(c, "bodyShell", bodies.Select(b => b.ShellIds.Select(id => id.Value)));

        c.Set("shellRepresentation", body.ShellRepresentation is { } rep
            ? [rep.OuterShellId.Value, .. rep.InnerShellIds.Select(id => id.Value)] : Array.Empty<int>());
        c.Set("sourceStepTextHash", body.SourceStepTextHash is { } hash ? [hash] : Array.Empty<string>());

        var curves = new RecordWriter();
        var curveIds = new List<int>();
        foreach (var (id, curve) in body.Geometry.Curves) { curveIds.Add(id.Value); curves.Begin(); WriteCurve(curves, curve); }
        c.Set("curveIds", curveIds.ToArray());
        curves.Flush(c, "curve");

        var surfaces = new RecordWriter();
        var surfaceIds = new List<int>();
        foreach (var (id, surface) in body.Geometry.Surfaces) { surfaceIds.Add(id.Value); surfaces.Begin(); WriteSurface(surfaces, surface); }
        c.Set("surfaceIds", surfaceIds.ToArray());
        surfaces.Flush(c, "surface");

        var b = body.Bindings;
        var edgeBindings = b.EdgeBindings.ToArray();
        c.Set("edgeBindingInts", edgeBindings.SelectMany(e => new[] { e.EdgeId.Value, e.CurveGeometryId.Value, e.TrimInterval is null ? 0 : 1, e.OrientedEdgeSense ? 1 : 0, e.SourceStepEntityId ?? -1 }).ToArray());
        c.Set("edgeBindingTrims", edgeBindings.SelectMany(e => e.TrimInterval is { } trim ? new[] { trim.Start, trim.End } : [0d, 0d]).ToArray());

        c.Set("faceBindingInts", b.FaceBindings.SelectMany(f => new[] { f.FaceId.Value, f.SurfaceGeometryId.Value, f.Orientation.IsAlignedWithSurface ? 1 : 0, f.SourceStepEntityId ?? -1 }).ToArray());

        var pcurves = new RecordWriter();
        foreach (var p in b.PcurveBindings)
        {
            pcurves.Begin();
            pcurves.Int(p.CoedgeId.Value, p.FaceId.Value, p.SurfaceGeometryId.Value, p.SameSense ? 1 : 0,
                p.SourceStepPcurveEntityId ?? -1, p.SourceStepCurveEntityId ?? -1, p.SourceStepSurfaceEntityId ?? -1);
            pcurves.OptionalText(p.SourceCurveType);
            WritePcurve(pcurves, p.Pcurve);
            pcurves.Int(p.Qualification is null ? 0 : 1);
            if (p.Qualification is { } q)
            {
                pcurves.Int((int)q.Origin, q.LiftSamples);
                pcurves.Double(q.MaximumLiftDeviationMillimetres, q.QualificationToleranceMillimetres);
                pcurves.OptionalText(q.RecoveryMethod);
                pcurves.OptionalText(q.SurfaceFamily);
            }
        }
        pcurves.Flush(c, "pcurve");

        c.Set("faceBoundaryRoles", b.FaceBoundaryRoleBindings.SelectMany(r => new[] { r.LoopId.Value, r.FaceId.Value, (int)r.Role, r.SourceStepEntityId ?? -1 }).ToArray());

        var vertexLoops = b.VertexLoopParameterBindings.ToArray();
        c.Set("vertexLoopInts", vertexLoops.SelectMany(v => new[] { v.LoopId.Value, v.FaceId.Value, v.SurfaceGeometryId.Value, v.VertexId.Value,
            v.Parameter is null ? 0 : 1, v.SourceStepLoopEntityId ?? -1, v.SourceStepVertexEntityId ?? -1 }).ToArray());
        c.Set("vertexLoopParameters", vertexLoops.SelectMany(v => v.Parameter is { } p ? new[] { p.U, p.V } : [0d, 0d]).ToArray());
        return c;
    }

    public static BrepBody Decode(BrepColumns c)
    {
        ArgumentNullException.ThrowIfNull(c);
        // Geometry constructors and restores refuse impossible values; report them as a bad file, not a crash.
        try { return DecodeCore(c); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"usd-brep-invalid: {e.Message}", e);
        }
    }

    private static BrepBody DecodeCore(BrepColumns c)
    {
        var t = new TopologyModel();
        var vertexIds = c.Ints("vertexIds");
        var hasPoint = Width(c.Ints("vertexHasPoint"), vertexIds.Length, 1, "vertexHasPoint");
        var points = Width(c.Doubles("vertexPoints"), vertexIds.Length, 3, "vertexPoints");
        var vertexPoints = new Dictionary<VertexId, Point3D>();
        for (var i = 0; i < vertexIds.Length; i++)
        {
            var id = new VertexId(vertexIds[i]);
            t.AddVertex(new Vertex(id));
            if (hasPoint[i] == 1) vertexPoints.Add(id, new Point3D(points[3 * i], points[3 * i + 1], points[3 * i + 2]));
        }

        var edgeIds = c.Ints("edgeIds");
        var edgeVertices = Width(c.Ints("edgeVertices"), edgeIds.Length, 2, "edgeVertices");
        for (var i = 0; i < edgeIds.Length; i++)
            t.AddEdge(new Edge(new EdgeId(edgeIds[i]), new VertexId(edgeVertices[2 * i]), new VertexId(edgeVertices[2 * i + 1])));

        var coedgeIds = c.Ints("coedgeIds");
        var links = Width(c.Ints("coedgeLinks"), coedgeIds.Length, 5, "coedgeLinks");
        for (var i = 0; i < coedgeIds.Length; i++)
            t.AddCoedge(new Coedge(new CoedgeId(coedgeIds[i]), new EdgeId(links[5 * i]), new LoopId(links[5 * i + 1]),
                new CoedgeId(links[5 * i + 2]), new CoedgeId(links[5 * i + 3]), links[5 * i + 4] == 1));

        var loopIds = c.Ints("loopIds");
        var loopVertex = Width(c.Ints("loopVertex"), loopIds.Length, 1, "loopVertex");
        var loopCoedges = ReadLists(c, "loopCoedge", loopIds.Length);
        for (var i = 0; i < loopIds.Length; i++)
            t.AddLoop(loopVertex[i] >= 0 ? Loop.VertexLoop(new LoopId(loopIds[i]), new VertexId(loopVertex[i]))
                : new Loop(new LoopId(loopIds[i]), loopCoedges[i].Select(id => new CoedgeId(id)).ToArray()));

        var faceIds = c.Ints("faceIds");
        var faceLoops = ReadLists(c, "faceLoop", faceIds.Length);
        for (var i = 0; i < faceIds.Length; i++)
            t.AddFace(new Face(new FaceId(faceIds[i]), faceLoops[i].Select(id => new LoopId(id)).ToArray()));

        var shellIds = c.Ints("shellIds");
        var shellFaces = ReadLists(c, "shellFace", shellIds.Length);
        for (var i = 0; i < shellIds.Length; i++)
            t.AddShell(new Shell(new ShellId(shellIds[i]), shellFaces[i].Select(id => new FaceId(id)).ToArray()));

        var bodyIds = c.Ints("bodyIds");
        var bodyShells = ReadLists(c, "bodyShell", bodyIds.Length);
        for (var i = 0; i < bodyIds.Length; i++)
            t.AddBody(new Body(new BodyId(bodyIds[i]), bodyShells[i].Select(id => new ShellId(id)).ToArray()));

        var geometry = new BrepGeometryStore();
        var curveIds = c.Ints("curveIds");
        var curves = new RecordReader(c, "curve", curveIds.Length);
        for (var i = 0; i < curveIds.Length; i++) { curves.Seek(i); geometry.AddCurve(new CurveGeometryId(curveIds[i]), ReadCurve(curves)); curves.End(); }
        var surfaceIds = c.Ints("surfaceIds");
        var surfaces = new RecordReader(c, "surface", surfaceIds.Length);
        for (var i = 0; i < surfaceIds.Length; i++) { surfaces.Seek(i); geometry.AddSurface(new SurfaceGeometryId(surfaceIds[i]), ReadSurface(surfaces)); surfaces.End(); }

        var bindings = new BrepBindingModel();
        var edgeInts = c.Ints("edgeBindingInts");
        if (edgeInts.Length % 5 != 0) throw Bad("edgeBindingInts", "is not a multiple of 5");
        var trims = Width(c.Doubles("edgeBindingTrims"), edgeInts.Length / 5, 2, "edgeBindingTrims");
        for (var i = 0; i < edgeInts.Length / 5; i++)
            bindings.AddEdgeBinding(new EdgeGeometryBinding(new EdgeId(edgeInts[5 * i]), new CurveGeometryId(edgeInts[5 * i + 1]),
                edgeInts[5 * i + 2] == 1 ? new ParameterInterval(trims[2 * i], trims[2 * i + 1]) : null, edgeInts[5 * i + 3] == 1)
            { SourceStepEntityId = Optional(edgeInts[5 * i + 4]) });

        var faceInts = c.Ints("faceBindingInts");
        if (faceInts.Length % 4 != 0) throw Bad("faceBindingInts", "is not a multiple of 4");
        for (var i = 0; i < faceInts.Length / 4; i++)
            bindings.AddFaceBinding(new FaceGeometryBinding(new FaceId(faceInts[4 * i]), new SurfaceGeometryId(faceInts[4 * i + 1]),
                faceInts[4 * i + 2] == 1, Optional(faceInts[4 * i + 3])));

        var pcurveCount = c.Ints("pcurveIntOffsets").Length - 1;
        var pcurves = new RecordReader(c, "pcurve", pcurveCount);
        for (var i = 0; i < pcurveCount; i++)
        {
            pcurves.Seek(i);
            var ids = pcurves.Ints(7);
            var sourceCurveType = pcurves.OptionalText();
            var geometryPcurve = ReadPcurve(pcurves);
            PcurveQualification? qualification = null;
            if (pcurves.Int() == 1)
            {
                var q = pcurves.Ints(2);
                var d = pcurves.Doubles(2);
                qualification = new PcurveQualification((PcurveBindingOrigin)q[0], d[0], d[1], q[1], pcurves.OptionalText()!, pcurves.OptionalText()!);
            }
            pcurves.End();
            bindings.AddPcurveBinding(new CoedgePcurveBinding(new CoedgeId(ids[0]), new FaceId(ids[1]), new SurfaceGeometryId(ids[2]), geometryPcurve,
                ids[3] == 1, Optional(ids[4]), Optional(ids[5]), sourceCurveType, Optional(ids[6]), qualification));
        }

        var roles = c.Ints("faceBoundaryRoles");
        if (roles.Length % 4 != 0) throw Bad("faceBoundaryRoles", "is not a multiple of 4");
        for (var i = 0; i < roles.Length / 4; i++)
            bindings.AddFaceBoundaryRoleBinding(new FaceBoundaryRoleBinding(new FaceId(roles[4 * i + 1]), new LoopId(roles[4 * i]),
                (FaceBoundaryRole)roles[4 * i + 2], Optional(roles[4 * i + 3])));

        var vlInts = c.Ints("vertexLoopInts");
        if (vlInts.Length % 7 != 0) throw Bad("vertexLoopInts", "is not a multiple of 7");
        var vlParams = Width(c.Doubles("vertexLoopParameters"), vlInts.Length / 7, 2, "vertexLoopParameters");
        for (var i = 0; i < vlInts.Length / 7; i++)
            bindings.AddVertexLoopParameterBinding(new VertexLoopParameterBinding(new LoopId(vlInts[7 * i]), new FaceId(vlInts[7 * i + 1]),
                new SurfaceGeometryId(vlInts[7 * i + 2]), new VertexId(vlInts[7 * i + 3]),
                vlInts[7 * i + 4] == 1 ? new SurfaceParameterPoint(vlParams[2 * i], vlParams[2 * i + 1]) : null,
                Optional(vlInts[7 * i + 5]), Optional(vlInts[7 * i + 6])));

        var rep = c.Ints("shellRepresentation");
        var shellRepresentation = rep.Length == 0 ? null
            : new BrepBodyShellRepresentation(new ShellId(rep[0]), rep.Skip(1).Select(id => new ShellId(id)).ToArray());
        var body = new BrepBody(t, geometry, bindings, vertexPoints, shellRepresentation, null);
        if (c.Strings("sourceStepTextHash") is [var hash]) body.SourceStepTextHash = hash;
        return body;
    }

    private static void WriteCurve(RecordWriter w, CurveGeometry curve)
    {
        if (curve.CertifiedIntersection is not null)
            throw new InvalidDataException("usd-brep-unsupported: certified cylinder intersection curves are not in format 1.0.");
        w.Text(curve.Kind.ToString());
        switch (curve.Kind)
        {
            case CurveGeometryKind.Line3:
                var line = curve.Line3!.Value; w.Point(line.Origin); w.Direction(line.Direction); break;
            case CurveGeometryKind.Circle3:
                var circle = curve.Circle3!.Value; w.Point(circle.Center); w.Direction(circle.Normal); w.Double(circle.Radius); w.Direction(circle.XAxis); w.Direction(circle.YAxis); break;
            case CurveGeometryKind.Ellipse3:
                var ellipse = curve.Ellipse3!.Value; w.Point(ellipse.Center); w.Direction(ellipse.Normal); w.Double(ellipse.MajorRadius, ellipse.MinorRadius); w.Direction(ellipse.XAxis); w.Direction(ellipse.YAxis); break;
            case CurveGeometryKind.Hyperbola3:
                var hyperbola = curve.Hyperbola3!.Value; w.Point(hyperbola.Center); w.Direction(hyperbola.PlaneNormal); w.Direction(hyperbola.AxisU); w.Direction(hyperbola.AxisV);
                w.Double(hyperbola.SemiAxisA, hyperbola.SemiAxisB); w.Int((int)hyperbola.Branch); break;
            case CurveGeometryKind.BSpline3:
                // Recovery provenance exists only on splines, so it is part of the spline record.
                WriteSpline(w, curve.BSpline3!.Value); WriteProvenance(w, curve.RecoveryProvenance); return;
            default:
                throw new InvalidDataException($"usd-brep-unsupported: {curve.Kind} curve '{curve.UnsupportedKind}' cannot be saved.");
        }
        if (curve.RecoveryProvenance is not null) throw new InvalidDataException($"usd-brep-unsupported: recovery provenance on a {curve.Kind} curve.");
    }

    private static CurveGeometry ReadCurve(RecordReader r)
    {
        var kind = Enum.Parse<CurveGeometryKind>(r.Text());
        CurveGeometry curve = kind switch
        {
            CurveGeometryKind.Line3 => CurveGeometry.FromLine(new Line3Curve(r.Point(), r.Direction())),
            CurveGeometryKind.Circle3 => CurveGeometry.FromCircle(Circle3Curve.Restore(r.Point(), r.Direction(), r.Double(), r.Direction(), r.Direction())),
            CurveGeometryKind.Ellipse3 => CurveGeometry.FromEllipse(Ellipse3Curve.Restore(r.Point(), r.Direction(), r.Double(), r.Double(), r.Direction(), r.Direction())),
            CurveGeometryKind.Hyperbola3 => CurveGeometry.FromHyperbola(Hyperbola3Curve.Restore(r.Point(), r.Direction(), r.Direction(), r.Direction(), r.Double(), r.Double(), (HyperbolaBranch)r.Int())),
            CurveGeometryKind.BSpline3 => ReadSpline(r) is var spline && ReadProvenance(r) is { } provenance
                ? CurveGeometry.FromRecoveredBSpline(spline, provenance) : CurveGeometry.FromBSpline(spline),
            _ => throw new InvalidDataException($"usd-brep-unsupported: curve kind {kind}.")
        };
        return curve;
    }

    private static void WriteSurface(RecordWriter w, SurfaceGeometry surface)
    {
        w.Text(surface.Kind.ToString());
        switch (surface.Kind)
        {
            case SurfaceGeometryKind.Plane:
                var plane = surface.Plane!.Value; w.Point(plane.Origin); w.Direction(plane.Normal); w.Direction(plane.UAxis); w.Direction(plane.VAxis); break;
            case SurfaceGeometryKind.Cylinder:
                var cylinder = surface.Cylinder!.Value; w.Point(cylinder.Origin); w.Direction(cylinder.Axis); w.Double(cylinder.Radius); w.Direction(cylinder.XAxis); w.Direction(cylinder.YAxis); break;
            case SurfaceGeometryKind.Cone:
                var cone = surface.Cone!.Value; w.Point(cone.PlacementOrigin); w.Direction(cone.Axis); w.Double(cone.PlacementRadius, cone.SemiAngleRadians); w.Direction(cone.ReferenceAxis); break;
            case SurfaceGeometryKind.Sphere:
                var sphere = surface.Sphere!.Value; w.Point(sphere.Center); w.Direction(sphere.Axis); w.Double(sphere.Radius); w.Direction(sphere.XAxis); w.Direction(sphere.YAxis); break;
            case SurfaceGeometryKind.Torus:
                var torus = surface.Torus!.Value; w.Point(torus.Center); w.Direction(torus.Axis); w.Double(torus.MajorRadius, torus.MinorRadius); w.Direction(torus.XAxis); w.Direction(torus.YAxis); break;
            case SurfaceGeometryKind.LinearExtrusion:
                var extrusion = surface.LinearExtrusion!.Value; WriteCurve(w, extrusion.Directrix);
                w.Double(extrusion.ExtrusionVector.X, extrusion.ExtrusionVector.Y, extrusion.ExtrusionVector.Z); break;
            case SurfaceGeometryKind.SurfaceOfRevolution:
                var revolution = surface.SurfaceOfRevolution!.Value; WriteCurve(w, revolution.Directrix); w.Point(revolution.AxisOrigin); w.Direction(revolution.AxisDirection);
                w.Int(revolution.DirectrixTrim is null ? 0 : 1);
                if (revolution.DirectrixTrim is { } trim) w.Double(trim.Start, trim.End);
                break;
            case SurfaceGeometryKind.BSplineSurfaceWithKnots:
                WriteSplineSurface(w, surface.BSplineSurfaceWithKnots!); WriteProvenance(w, surface.RecoveryProvenance); return;
            case SurfaceGeometryKind.Ellipsoid:
                var e = surface.Ellipsoid!; w.Point(e.Center); w.Direction(e.Axis); w.Direction(e.XAxis); w.Double(e.RadiusX, e.RadiusY, e.RadiusZ); w.Int(e.Northern ? 1 : 0); break;
            default:
                throw new InvalidDataException($"usd-brep-unsupported: surface kind {surface.Kind}.");
        }
        if (surface.RecoveryProvenance is not null) throw new InvalidDataException($"usd-brep-unsupported: recovery provenance on a {surface.Kind} surface.");
    }

    private static SurfaceGeometry ReadSurface(RecordReader r)
    {
        var kind = Enum.Parse<SurfaceGeometryKind>(r.Text());
        SurfaceGeometry surface = kind switch
        {
            SurfaceGeometryKind.Plane => SurfaceGeometry.FromPlane(PlaneSurface.Restore(r.Point(), r.Direction(), r.Direction(), r.Direction())),
            SurfaceGeometryKind.Cylinder => SurfaceGeometry.FromCylinder(CylinderSurface.Restore(r.Point(), r.Direction(), r.Double(), r.Direction(), r.Direction())),
            SurfaceGeometryKind.Cone => SurfaceGeometry.FromCone(new ConeSurface(r.Point(), r.Direction(), r.Double(), r.Double(), r.Direction())),
            SurfaceGeometryKind.Sphere => SurfaceGeometry.FromSphere(SphereSurface.Restore(r.Point(), r.Direction(), r.Double(), r.Direction(), r.Direction())),
            SurfaceGeometryKind.Torus => SurfaceGeometry.FromTorus(TorusSurface.Restore(r.Point(), r.Direction(), r.Double(), r.Double(), r.Direction(), r.Direction())),
            SurfaceGeometryKind.LinearExtrusion => SurfaceGeometry.FromLinearExtrusion(new LinearExtrusionSurface(ReadCurve(r), new Vector3D(r.Double(), r.Double(), r.Double()))),
            SurfaceGeometryKind.SurfaceOfRevolution => ReadRevolution(r),
            SurfaceGeometryKind.BSplineSurfaceWithKnots => ReadSplineSurface(r) is var net && ReadProvenance(r) is { } provenance
                ? SurfaceGeometry.FromRecoveredBSplineSurfaceWithKnots(net, provenance) : SurfaceGeometry.FromBSplineSurfaceWithKnots(net),
            SurfaceGeometryKind.Ellipsoid => SurfaceGeometry.FromEllipsoid(new EllipsoidSurface(r.Point(), r.Direction(), r.Direction(), r.Double(), r.Double(), r.Double(), r.Int() == 1)),
            _ => throw new InvalidDataException($"usd-brep-unsupported: surface kind {kind}.")
        };
        return surface;
    }

    private static SurfaceGeometry ReadRevolution(RecordReader r)
    {
        var directrix = ReadCurve(r);
        var origin = r.Point();
        var axis = r.Direction();
        ParameterInterval? trim = r.Int() == 1 ? new ParameterInterval(r.Double(), r.Double()) : null;
        return SurfaceGeometry.FromSurfaceOfRevolution(new SurfaceOfRevolutionSurface(directrix, origin, axis, trim));
    }

    private static void WriteSpline(RecordWriter w, BSpline3Curve spline)
    {
        w.Int(spline.Degree, spline.ControlPoints.Count, spline.KnotMultiplicities.Count, spline.ClosedCurve ? 1 : 0, spline.SelfIntersect ? 1 : 0);
        w.Int([.. spline.KnotMultiplicities]);
        foreach (var p in spline.ControlPoints) w.Point(p);
        w.Double([.. spline.KnotValues]);
        w.OptionalText(spline.CurveForm);
        w.OptionalText(spline.KnotSpec);
    }

    private static BSpline3Curve ReadSpline(RecordReader r)
    {
        var head = r.Ints(5);
        var multiplicities = r.Ints(head[2]);
        var controls = Enumerable.Range(0, head[1]).Select(_ => r.Point()).ToArray();
        var knots = r.Doubles(head[2]);
        return new BSpline3Curve(head[0], controls, multiplicities, knots, r.OptionalText()!, head[3] == 1, head[4] == 1, r.OptionalText()!);
    }

    private static void WriteSplineSurface(RecordWriter w, BSplineSurfaceWithKnots s)
    {
        var rows = s.ControlPoints.Count;
        var columns = rows == 0 ? 0 : s.ControlPoints[0].Count;
        if (s.ControlPoints.Any(row => row.Count != columns)) throw new InvalidDataException("usd-brep-unsupported: ragged spline control net.");
        w.Int(s.DegreeU, s.DegreeV, rows, columns, s.KnotMultiplicitiesU.Count, s.KnotMultiplicitiesV.Count,
            s.UClosed ? 1 : 0, s.VClosed ? 1 : 0, s.SelfIntersect ? 1 : 0, s.IsRational ? 1 : 0);
        w.Int([.. s.KnotMultiplicitiesU]);
        w.Int([.. s.KnotMultiplicitiesV]);
        foreach (var row in s.ControlPoints) foreach (var p in row) w.Point(p);
        w.Double([.. s.KnotValuesU]);
        w.Double([.. s.KnotValuesV]);
        if (s.IsRational) foreach (var row in s.Weights!) w.Double([.. row]);
        w.OptionalText(s.SurfaceForm);
        w.OptionalText(s.KnotSpec);
    }

    private static BSplineSurfaceWithKnots ReadSplineSurface(RecordReader r)
    {
        var head = r.Ints(10);
        var multU = r.Ints(head[4]);
        var multV = r.Ints(head[5]);
        var controls = Enumerable.Range(0, head[2]).Select(_ => (IReadOnlyList<Point3D>)Enumerable.Range(0, head[3]).Select(_ => r.Point()).ToArray()).ToArray();
        var knotsU = r.Doubles(head[4]);
        var knotsV = r.Doubles(head[5]);
        IReadOnlyList<IReadOnlyList<double>>? weights = head[9] == 1
            ? Enumerable.Range(0, head[2]).Select(_ => (IReadOnlyList<double>)r.Doubles(head[3])).ToArray() : null;
        var form = r.OptionalText();
        var spec = r.OptionalText();
        return new BSplineSurfaceWithKnots(head[0], head[1], controls, form!, head[6] == 1, head[7] == 1, head[8] == 1,
            multU, multV, knotsU, knotsV, spec!, weights!);
    }

    private static void WritePcurve(RecordWriter w, PcurveGeometry p)
    {
        w.Int((int)p.Kind, p.Points.Count);
        w.Double(p.Domain.Start, p.Domain.End);
        foreach (var point in p.Points) w.Double(point.U, point.V);
        w.Int(p.PolynomialCurve is null ? 0 : 1);
        if (p.PolynomialCurve is { } spline) WriteSpline(w, spline);
        w.Int(p.RationalWeights is null ? -1 : p.RationalWeights.Count);
        if (p.RationalWeights is { } weights) w.Double([.. weights]);
    }

    private static PcurveGeometry ReadPcurve(RecordReader r)
    {
        var head = r.Ints(2);
        var domain = new ParameterInterval(r.Double(), r.Double());
        var points = Enumerable.Range(0, head[1]).Select(_ => new SurfaceParameterPoint(r.Double(), r.Double())).ToArray();
        BSpline3Curve? spline = r.Int() == 1 ? ReadSpline(r) : null;
        var weightCount = r.Int();
        var weights = weightCount >= 0 ? r.Doubles(weightCount) : null;
        return (PcurveGeometryKind)head[0] switch
        {
            PcurveGeometryKind.Line => PcurveGeometry.Line(domain, points[0], points[1]),
            PcurveGeometryKind.Circle => PcurveGeometry.Circle(domain, points[0], points[1].U, points[1].V),
            PcurveGeometryKind.Ellipse => PcurveGeometry.Ellipse(domain, points[0], points[1], points[2]),
            PcurveGeometryKind.Polyline => PcurveGeometry.Polyline(domain, points),
            PcurveGeometryKind.Polynomial when spline is { } s => weights is null ? PcurveGeometry.Polynomial(domain, s) : PcurveGeometry.RationalPolynomial(domain, s, weights),
            var kind => throw new InvalidDataException($"usd-brep-invalid: pcurve kind {kind} is missing its data.")
        };
    }

    private static void WriteProvenance(RecordWriter w, SplineRecoveryProvenance? p)
    {
        w.Int(p is null ? 0 : 1);
        if (p is null) return;
        w.OptionalText(p.SourceGeometryKind);
        w.OptionalText(p.RecoveryMethod);
        w.Double(p.RecoveryToleranceMillimetres, p.MeasuredMaxDeviationMillimetres);
        w.Int(p.AnalyticRecognitionAttempted ? 1 : 0, p.RationalSourceRetained ? 1 : 0);
        w.OptionalText(p.AnalyticRecognitionResult);
        w.OptionalText(p.SourceEntityIdentity);
    }

    private static SplineRecoveryProvenance? ReadProvenance(RecordReader r)
    {
        if (r.Int() == 0) return null;
        var kind = r.OptionalText();
        var method = r.OptionalText();
        var d = r.Doubles(2);
        var flags = r.Ints(2);
        return new SplineRecoveryProvenance(kind!, method!, d[0], d[1], flags[0] == 1, r.OptionalText()!, flags[1] == 1, r.OptionalText()!);
    }

    private static void Lists(BrepColumns c, string name, IEnumerable<IEnumerable<int>> lists)
    {
        var offsets = new List<int> { 0 };
        var values = new List<int>();
        foreach (var list in lists) { values.AddRange(list); offsets.Add(values.Count); }
        c.Set(name + "Offsets", offsets.ToArray());
        c.Set(name + "s", values.ToArray());
    }

    private static int[][] ReadLists(BrepColumns c, string name, int count)
    {
        var offsets = c.Ints(name + "Offsets");
        var values = c.Ints(name + "s");
        if (offsets.Length != count + 1 || offsets[0] != 0 || offsets[^1] != values.Length || offsets.Zip(offsets.Skip(1)).Any(p => p.First > p.Second))
            throw Bad(name + "Offsets", $"does not index {count} lists");
        return Enumerable.Range(0, count).Select(i => values[offsets[i]..offsets[i + 1]]).ToArray();
    }

    private static T[] Width<T>(T[] values, int count, int width, string name) =>
        values.Length == count * width ? values : throw Bad(name, $"has {values.Length} values for {count} entries of {width}");

    private static int? Optional(int value) => value < 0 ? null : value;

    private static void Refuse(bool absent, string what)
    {
        if (!absent) throw new InvalidDataException($"usd-brep-unsupported: bodies carrying {what} are not in format 1.0.");
    }

    private static InvalidDataException Bad(string name, string problem) => new($"usd-brep-invalid: '{name}' {problem}.");

    /// <summary>Per-entity streams of ints, doubles and strings with offsets, so each
    /// record reads back by kind without a schema per geometry type.</summary>
    private sealed class RecordWriter
    {
        private readonly List<int> ints = [], intOffsets = [];
        private readonly List<double> doubles = [];
        private readonly List<int> doubleOffsets = [];
        private readonly List<string> texts = [];
        private readonly List<int> textOffsets = [];

        public void Begin() { intOffsets.Add(ints.Count); doubleOffsets.Add(doubles.Count); textOffsets.Add(texts.Count); }
        public void Int(params int[] values) => ints.AddRange(values);
        public void Double(params double[] values) => doubles.AddRange(values);
        public void Text(string value) => texts.Add(value);
        // Null and empty differ: "-" is null, "=" prefixes a present value.
        public void OptionalText(string? value) => texts.Add(value is null ? "-" : "=" + value);
        public void Point(Point3D p) => Double(p.X, p.Y, p.Z);
        public void Direction(Direction3D d) => Double(d.X, d.Y, d.Z);

        public void Flush(BrepColumns c, string name)
        {
            c.Set(name + "IntOffsets", [.. intOffsets, ints.Count]);
            c.Set(name + "Ints", ints.ToArray());
            c.Set(name + "DoubleOffsets", [.. doubleOffsets, doubles.Count]);
            c.Set(name + "Doubles", doubles.ToArray());
            c.Set(name + "TextOffsets", [.. textOffsets, texts.Count]);
            c.Set(name + "Texts", texts.ToArray());
        }
    }

    private sealed class RecordReader(BrepColumns c, string name, int count)
    {
        private readonly int[] intOffsets = Check(c.Ints(name + "IntOffsets"), c.Ints(name + "Ints").Length, count, name + "IntOffsets");
        private readonly int[] ints = c.Ints(name + "Ints");
        private readonly int[] doubleOffsets = Check(c.Ints(name + "DoubleOffsets"), c.Doubles(name + "Doubles").Length, count, name + "DoubleOffsets");
        private readonly double[] doubles = c.Doubles(name + "Doubles");
        private readonly int[] textOffsets = Check(c.Ints(name + "TextOffsets"), c.Strings(name + "Texts").Length, count, name + "TextOffsets");
        private readonly string[] texts = c.Strings(name + "Texts");
        private int record, i, d, s;

        public void Seek(int index) { record = index; i = intOffsets[index]; d = doubleOffsets[index]; s = textOffsets[index]; }

        // Every value of a record must be consumed: a short read means a layout mismatch.
        public void End()
        {
            if (i != intOffsets[record + 1] || d != doubleOffsets[record + 1] || s != textOffsets[record + 1])
                throw Bad(name, $"record {record} does not match its layout");
        }

        public int Int() => i < intOffsets[record + 1] ? ints[i++] : throw Bad(name, $"record {record} ends early");
        public int[] Ints(int n) => Enumerable.Range(0, n).Select(_ => Int()).ToArray();
        public double Double() => d < doubleOffsets[record + 1] ? doubles[d++] : throw Bad(name, $"record {record} ends early");
        public double[] Doubles(int n) => Enumerable.Range(0, n).Select(_ => Double()).ToArray();
        public string Text() => s < textOffsets[record + 1] ? texts[s++] : throw Bad(name, $"record {record} ends early");
        public string? OptionalText() => Text() is var t && t == "-" ? null : t.StartsWith('=') ? t[1..] : throw Bad(name, $"record {record} has a malformed text value");
        public Point3D Point() => new(Double(), Double(), Double());
        public Direction3D Direction() => StoredFrame.Direction(Double(), Double(), Double());

        private static int[] Check(int[] offsets, int length, int count, string column) =>
            offsets.Length == count + 1 && offsets[0] == 0 && offsets[^1] == length && offsets.Zip(offsets.Skip(1)).All(p => p.First <= p.Second)
                ? offsets : throw Bad(column, $"does not index {count} records");
    }
}
