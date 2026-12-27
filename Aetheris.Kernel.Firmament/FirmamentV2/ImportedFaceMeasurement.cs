using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// What can be measured of one face of an imported body: the facts a <c>Recognize</c> region states as evidence. Lengths are
/// millimetres. <see cref="Normal"/> points out of the material and is given for planes. <see cref="Center"/> is the
/// centroid of a plane face, and for a cylinder the point of its axis halfway along the face.
/// </summary>
public sealed record ImportedFaceMeasurement(FaceId Face, string? StepEntity, string Kind, double? Area, Vector3D? Normal, double? Radius, Vector3D? Axis, Point3D? Center)
{
    private const int Samples = 96;

    public static IReadOnlyList<ImportedFaceMeasurement> All(BrepBody body)
    {
        var meshed = new Lazy<IReadOnlyDictionary<FaceId, double>>(() => Meshed(body));
        return body.Topology.Faces.Select(face => Of(body, face.Id, meshed)).ToArray();
    }

    public static ImportedFaceMeasurement Of(BrepBody body, FaceId face) => Of(body, face, new(() => Meshed(body)));

    private static ImportedFaceMeasurement Of(BrepBody body, FaceId face, Lazy<IReadOnlyDictionary<FaceId, double>> meshed)
    {
        var binding = body.Bindings.FaceBindings.First(b => b.FaceId == face);
        var entity = binding.SourceStepEntityId is { } id ? "#" + id.ToString(CultureInfo.InvariantCulture) : null;
        if (!body.TryGetFaceSurface(face, out var surface) || surface is null) return new(face, entity, "Unknown", null, null, null, null, null);
        double? Mesh() => meshed.Value.TryGetValue(face, out var area) ? area : null;
        switch (surface.Kind)
        {
            case SurfaceGeometryKind.Plane:
            {
                var plane = surface.Plane!.Value; var normal = plane.Normal.ToVector() * (binding.Orientation.IsAlignedWithSurface ? 1 : -1);
                Vector3D u = plane.UAxis.ToVector(), v = plane.VAxis.ToVector();
                var loops = Loops(body, face)?.Select(loop => Integrate(loop, p => ((p - plane.Origin).Dot(u), (p - plane.Origin).Dot(v)),
                    (a, b) => { double mu = (a.Item1 + b.Item1) / 2, mv = (a.Item2 + b.Item2) / 2, du = b.Item1 - a.Item1, dv = b.Item2 - a.Item2, cross = (mu * dv - mv * du) / 2;
                        return [cross, cross * mu * 2 / 3, cross * mv * 2 / 3]; })).ToArray();
                if (loops is not { Length: > 0 }) return new(face, entity, "Planar", Mesh(), normal, null, null, null);
                // The largest loop is the outline; the others are holes, whichever way they run.
                loops = loops.Select(l => l[0] < 0 ? l.Select(x => -x).ToArray() : l).OrderByDescending(l => l[0]).ToArray();
                var total = Enumerable.Range(0, 3).Select(i => loops[0][i] - loops.Skip(1).Sum(l => l[i])).ToArray();
                return new(face, entity, "Planar", total[0], normal, null, null, plane.Origin + u * (total[1] / total[0]) + v * (total[2] / total[0]));
            }
            case SurfaceGeometryKind.Cylinder:
            {
                var c = surface.Cylinder!.Value; Vector3D axis = c.Axis.ToVector(), x = c.XAxis.ToVector(), y = c.YAxis.ToVector();
                (double, double) Unroll(Point3D p) { var d = p - c.Origin; return (Math.Atan2(d.Dot(y), d.Dot(x)), d.Dot(axis)); }
                var loops = Loops(body, face); if (loops is null || loops.Count == 0) return new(face, entity, "Cylindrical", Mesh(), null, c.Radius, axis, null);
                var heights = loops.SelectMany(loop => loop).SelectMany(edge => new[] { 0, .25, .5, .75, 1 }.Select(edge)).Select(p => Unroll(p).Item2).ToArray();
                return new(face, entity, "Cylindrical", c.Radius * Around(loops.Select(loop => Integrate(loop, Unroll, Band)).ToArray()), null, c.Radius, axis, c.Origin + axis * ((heights.Min() + heights.Max()) / 2));
            }
            default: return new(face, entity, surface.Kind.ToString(), Mesh(), null, surface.Sphere?.Radius, null, null);
        }
    }

    // Height times turn along a step, and the turn itself.
    private static double[] Band((double, double) a, (double, double) b)
    {
        var turn = Math.IEEERemainder(b.Item1 - a.Item1, 2 * Math.PI);
        return [(a.Item2 + b.Item2) / 2 * turn, turn];
    }

    // The unrolled area inside loops of which some go all the way round.
    private static double Around(double[][] loops)
    {
        var round = loops.Where(l => Math.Abs(l[1]) > Math.PI).ToArray(); var closed = loops.Where(l => Math.Abs(l[1]) <= Math.PI).Select(l => Math.Abs(l[0])).OrderDescending().ToArray();
        if (round.Length == 0) return closed[0] - closed.Skip(1).Sum();
        var levels = round.Select(l => l[0] / Math.Sign(l[1])).ToArray();
        return levels.Max() - levels.Min() - closed.Sum();
    }

    /// <summary>The sum of a quantity over steps along a loop, extrapolated from two step sizes.</summary>
    private static double[] Integrate(IReadOnlyList<Func<double, Point3D>> loop, Func<Point3D, (double, double)> place, Func<(double, double), (double, double), double[]> step)
    {
        double[] Sum(int n)
        {
            double[]? sum = null;
            foreach (var edge in loop)
            {
                var last = place(edge(0));
                for (var i = 1; i <= n; i++)
                {
                    var next = place(edge((double)i / n)); var part = step(last, next); last = next;
                    sum = sum is null ? part : sum.Zip(part, (a, b) => a + b).ToArray();
                }
            }
            return sum!;
        }
        return Sum(Samples).Zip(Sum(2 * Samples), (coarse, fine) => (4 * fine - coarse) / 3).ToArray();
    }

    // Each loop as edges run head to tail, from 0 to 1. Null when an edge has no curve that can be followed.
    private static IReadOnlyList<IReadOnlyList<Func<double, Point3D>>>? Loops(BrepBody body, FaceId face)
    {
        var loops = new List<IReadOnlyList<Func<double, Point3D>>>();
        foreach (var loop in body.GetLoopIds(face))
        {
            var edges = new List<Func<double, Point3D>>();
            foreach (var id in body.GetCoedgeIds(loop))
            {
                var coedge = body.Topology.GetCoedge(id);
                if (!body.TryGetEdgeCurve(coedge.EdgeId, out var curve) || curve is null || !body.Bindings.TryGetEdgeBinding(coedge.EdgeId, out var binding)) return null;
                if (Follow(curve) is not { } at) return null;
                var range = binding.TrimInterval ?? new ParameterInterval(0, 1); double from = range.Start, to = range.End;
                if (coedge.IsReversed) (from, to) = (to, from);
                edges.Add(t => at(from + (to - from) * t));
            }
            if (edges.Count == 0) continue;
            // An edge's parameter can run against its coedge, so each is turned to start where the last one ended.
            static double Gap(Point3D p, Func<double, Point3D> edge) => Math.Min((edge(0) - p).Length, (edge(1) - p).Length);
            for (var i = 0; i < edges.Count; i++)
            {
                var edge = edges[i];
                if (i == 0 ? edges.Count > 1 && Gap(edge(0), edges[1]) < Gap(edge(1), edges[1]) - 1e-9 : (edge(1) - edges[i - 1](1)).Length < (edge(0) - edges[i - 1](1)).Length - 1e-9)
                    edges[i] = t => edge(1 - t);
            }
            loops.Add(edges);
        }
        return loops;
    }

    private static Func<double, Point3D>? Follow(CurveGeometry curve) => curve.Kind switch
    {
        CurveGeometryKind.Line3 => curve.Line3!.Value.Evaluate,
        CurveGeometryKind.Circle3 => curve.Circle3!.Value.Evaluate,
        CurveGeometryKind.BSpline3 => curve.BSpline3!.Value.Evaluate,
        CurveGeometryKind.Ellipse3 => curve.Ellipse3!.Value.Evaluate,
        CurveGeometryKind.Hyperbola3 => curve.Hyperbola3!.Value.Evaluate,
        _ => null,
    };

    // Other surfaces: the triangles of a fine mesh of the whole body.
    private static IReadOnlyDictionary<FaceId, double> Meshed(BrepBody body)
    {
        var result = BrepMassProperties.EvaluateEnclosure(body, new(.01, Math.PI / 36, 1, MaximumSegments: 256));
        return result.FaceContributions.GroupBy(c => c.FaceId).ToDictionary(g => g.Key, g => g.Sum(c => c.SurfaceArea));
    }

    /// <summary>How the face would be named: a line for a <c>Recognize</c> block.</summary>
    public string Declaration(string name, IReadOnlyList<ImportedFaceMeasurement> all)
    {
        var kind = Kind is "Planar" or "Cylindrical" ? Kind : "FaceSet"; var evidence = new ImportedRegionEvidence(Radius: kind == "Cylindrical" ? Rounded(Radius!.Value) : null, Area: Area is { } a ? Rounded(a) : null,
            Normal: Normal is { } n ? new(Rounded(n.X), Rounded(n.Y), Rounded(n.Z)) : null);
        if (Center is { } at && evidence.Matches(kind, all).Count > 1) evidence = evidence with { Center = new(Rounded(at.X), Rounded(at.Y), Rounded(at.Z)) };
        return $"Region {name} {{ kind: {kind}; stepFaceEntities: [\"{StepEntity}\"]; evidence: {{ {evidence} }} }}";
    }

    private static double Rounded(double value) => value == 0 ? 0 : double.Parse(value.ToString("G7", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) is var r && Math.Abs(r) < 1e-9 ? 0 : r;
}

/// <summary>What a region claims of its faces, in millimetres.</summary>
public sealed record ImportedRegionEvidence(double? Radius = null, double? Area = null, Vector3D? Normal = null, Point3D? Center = null)
{
    /// <summary>How far a measured value may be from the stated one.</summary>
    private const double AreaShare = 1e-3, LengthMillimetres = .01, CenterMillimetres = .05, NormalDegrees = .1;

    /// <summary>What contradicts the evidence, each as "states X, measures Y".</summary>
    public IReadOnlyList<string> Contradictions(string kind, IReadOnlyList<ImportedFaceMeasurement> faces)
    {
        var found = new List<string>();
        if (kind is "Planar" or "Cylindrical") foreach (var face in faces.Where(f => f.Kind != kind)) found.Add($"{face.StepEntity} is {face.Kind}, not {kind}");
        if (found.Count > 0) return found;
        if (Area is { } area && faces.Sum(f => f.Area) is var measured && !(Math.Abs(measured!.Value - area) <= AreaShare * area)) found.Add($"area states {N(area)} mm2, measures {N(measured.Value)} mm2");
        foreach (var face in faces)
        {
            if (Radius is { } radius && !(face.Radius is { } r && Math.Abs(r - radius) <= LengthMillimetres)) found.Add($"radius states {N(radius)} mm, {face.StepEntity} measures {(face.Radius is { } known ? N(known) + " mm" : "none")}");
            if (Normal is { } normal && !(face.Normal is { } n && n.Dot(normal / normal.Length) >= Math.Cos(NormalDegrees * Math.PI / 180))) found.Add($"normal states {V(normal)}, {face.StepEntity} faces {(face.Normal is { } known ? V(known) : "no single way")}");
            if (Center is { } center && !(face.Center is { } c && (c - center).Length <= CenterMillimetres)) found.Add($"center states {P(center)}, {face.StepEntity} measures {(face.Center is { } known ? P(known) : "none")}");
        }
        return found;
    }

    /// <summary>The single faces of a body that agree with the evidence.</summary>
    public IReadOnlyList<ImportedFaceMeasurement> Matches(string kind, IReadOnlyList<ImportedFaceMeasurement> all) => all.Where(face => (kind != "FaceSet" || face.Kind is not ("Planar" or "Cylindrical")) && Contradictions(kind, [face]).Count == 0).ToArray();

    private static string N(double v) => v.ToString("G7", CultureInfo.InvariantCulture);
    private static string V(Vector3D v) => $"[{N(Math.Round(v.X, 6) + 0d)}, {N(Math.Round(v.Y, 6) + 0d)}, {N(Math.Round(v.Z, 6) + 0d)}]";
    private static string P(Point3D p) => $"[{N(Math.Round(p.X, 4) + 0d)}, {N(Math.Round(p.Y, 4) + 0d)}, {N(Math.Round(p.Z, 4) + 0d)}] mm";

    /// <summary>As written in source.</summary>
    public override string ToString() => string.Join("; ", new[]
    {
        Radius is { } r ? $"radius: {N(r)}mm" : null, Normal is { } n ? $"normal: {V(n)}" : null, Area is { } a ? $"area: {N(a)}mm2" : null,
        Center is { } c ? $"center: Point3({N(c.X)}mm, {N(c.Y)}mm, {N(c.Z)}mm)" : null,
    }.OfType<string>());
}
