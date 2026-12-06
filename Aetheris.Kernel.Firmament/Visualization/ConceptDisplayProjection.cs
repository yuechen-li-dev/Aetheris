using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Visualization;

/// <summary>Definition-local millimetre guides, separate from material and exported topology.</summary>
public sealed record ConceptDisplayWire(string Id, string Owner, string Kind, double[] Points, string Provenance);

/// <summary>Projects bound values only. Infinite planes/axes use a finite 40 mm display guide.</summary>
public static class ConceptDisplayProjection
{
    public static IReadOnlyList<ConceptDisplayWire> Project(FirmamentStepExportResult export) =>
        [.. Project(export.ConceptDisplayValues), .. export.ConceptDisplaySource is { } source ? ProjectConstruction(source) : []];

    /// <summary>
    /// The 2D construction guides a model draws with (Rect2, Line2, Arc2, Circle2, Point2, Paths…), placed on their
    /// layout's plane: a <c>Concept Struct</c>'s <c>on XZ</c> or <c>on YZ</c>, else XY. These are the bound guides the
    /// Profiles trace, from the same owner IntelliDraft reads. Display only: a source it can't bind shows none.
    /// </summary>
    public static IReadOnlyList<ConceptDisplayWire> ProjectConstruction(string source)
    {
        try
        {
            var binding = new FirmamentDomainBinding(source, "concepts.firmament", "Model", new HashSet<string>());
            var (points, guides, _) = binding.InspectConstruction();
            if (guides.Count == 0 && points.Count == 0) return [];
            // Which layout declares each guide, and that layout's plane.
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            var frames = new Dictionary<string, ConstructionPlane>(StringComparer.Ordinal);
            var declarations = FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(binding.Source).Document).ToArray();
            // A Profile's own outline is material, not construction.
            var profiles = declarations.Where(d => d.Type.Name.Text == "Profile" && d.Name is not null).Select(d => d.Name!.Text).ToHashSet(StringComparer.Ordinal);
            // (`Profile p = Rect2 {…}` binds as the generated guide `p__Boundary`.)
            bool OfProfile(string key) { var head = key.Split('.')[0]; var cut = head.IndexOf("__", StringComparison.Ordinal); return profiles.Contains(cut > 0 ? head[..cut] : head); }
            guides = guides.Where(g => !OfProfile(g.Key)).ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);
            points = points.Where(p => !OfProfile(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var layout in declarations
                         .Where(d => d.Type.Name.Text == "Struct" && d.Name is not null && d.Modifiers.Any(m => m.Name.Text == "Concept")))
            {
                var guidesHere = (layout.Body?.Statements.OfType<DeclarationSyntax>() ?? []).Where(d => d.Name is not null).Select(d => d.Name!.Text).ToArray();
                if (guidesHere.Length == 0) continue;
                if (ProfileAuthoringParser.ResolveNamedConstructionPlane(binding.Source, layout.Name!.Text, []) is not { } frame) continue;
                frames[layout.Name.Text] = frame;
                foreach (var guide in guidesHere) owners.TryAdd(guide, layout.Name.Text);
            }
            var wires = new List<ConceptDisplayWire>();
            (string Owner, ConstructionPlane Frame) Place(string key)
            {
                var head = key.Split('.')[0];
                return owners.TryGetValue(head, out var owner) ? (owner + "." + key, frames[owner]) : (key, ConstructionPlane.WorldXY);
            }
            double[] World(ConstructionPlane frame, (double X, double Y) p) { var w = frame.ToWorld(p); return [w.X, w.Y, w.Z]; }
            foreach (var (key, curve) in guides.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var (owner, frame) = Place(key);
                var samples = Sample(curve);
                if (samples.Count >= 2) Line(owner, owner, "Guide", samples.Select(p => World(frame, p)).ToArray(), "Construction guide", wires);
            }
            // Named points (a Point2), not the corners and midpoints a guide implies.
            foreach (var (key, point) in points.Where(p => !p.Key.Contains('.')).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var (owner, frame) = Place(key);
                var u = frame.AxisX.ToVector(); var v = frame.AxisY.ToVector(); var c = World(frame, point);
                Line(owner + ":u", owner, "Point", [[c[0] - u.X, c[1] - u.Y, c[2] - u.Z], [c[0] + u.X, c[1] + u.Y, c[2] + u.Z]], "Construction point", wires);
                Line(owner + ":v", owner, "Point", [[c[0] - v.X, c[1] - v.Y, c[2] - v.Z], [c[0] + v.X, c[1] + v.Y, c[2] + v.Z]], "Construction point", wires);
            }
            return wires;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException or KeyNotFoundException or FormatException)
        {
            return [];
        }
    }

    private static IReadOnlyList<(double X, double Y)> Sample(LineArcProfileCurve2D curve)
    {
        (double X, double Y) Polar((double X, double Y) c, double r, double a) => (c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
        static int Steps(double sweep) => Math.Max(4, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24)));
        switch (curve)
        {
            case LineArcLineSegment2D line: return [line.Start, line.End];
            case LineArcCircularArc2D arc:
                { var n = Steps(arc.SweepAngleRadians); return Enumerable.Range(0, n + 1).Select(i => Polar(arc.Center, arc.Radius, arc.StartAngleRadians + arc.SweepAngleRadians * i / n)).ToArray(); }
            case LineArcFullCircle2D circle:
                { var n = Steps(2 * Math.PI); return Enumerable.Range(0, n + 1).Select(i => Polar(circle.Center, circle.Radius, 2 * Math.PI * i / n)).ToArray(); }
            case LineArcFullEllipse2D e:
                {
                    var n = Steps(2 * Math.PI); var (cos, sin) = (Math.Cos(e.RotationRadians), Math.Sin(e.RotationRadians));
                    return Enumerable.Range(0, n + 1).Select(i => 2 * Math.PI * i / n).Select(t => (X: e.MajorRadius * Math.Cos(t), Y: e.MinorRadius * Math.Sin(t)))
                        .Select(p => (e.Center.X + p.X * cos - p.Y * sin, e.Center.Y + p.X * sin + p.Y * cos)).ToArray();
                }
            case LineArcCubicBezier2D b:
                return Enumerable.Range(0, 17).Select(i => i / 16d).Select(t =>
                {
                    double m = 1 - t, a = m * m * m, b1 = 3 * m * m * t, c = 3 * m * t * t, d = t * t * t;
                    return (a * b.Start.X + b1 * b.Control1.X + c * b.Control2.X + d * b.End.X, a * b.Start.Y + b1 * b.Control1.Y + c * b.Control2.Y + d * b.End.Y);
                }).ToArray();
            default: return [];
        }
    }

    public static IReadOnlyList<ConceptDisplayWire> Project(ConceptIrDocument? document)
        => Project(document?.Structs ?? []);

    public static IReadOnlyList<ConceptDisplayWire> Project(IReadOnlyList<ConceptIrStructInstance> structs)
    {
        var wires = new List<ConceptDisplayWire>();
        foreach (var instance in structs)
            foreach (var (name, value) in instance.Members.OrderBy(p => p.Key, StringComparer.Ordinal))
                Add(value, instance.Name + "." + name, wires);
        return wires;
    }

    public static IReadOnlyList<ConceptDisplayWire> Project(SemanticValue root)
    {
        var wires = new List<ConceptDisplayWire>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Visit(SemanticValue value)
        {
            if (!visited.Add(value.StableIdentity)) return;
            var owner = value.StableIdentity;
            foreach (var binding in value.Bindings)
                switch (binding)
                {
                    case ExactPointBinding p: Point(owner, [p.X, p.Y, p.Z], "Bound semantic point", wires); break;
                    case ExactAxisBinding a: Axis(owner, [a.OriginX, a.OriginY, a.OriginZ], [a.DirectionX, a.DirectionY, a.DirectionZ], "Bound semantic axis", wires); break;
                    case ExactPlaneBinding p: Plane(owner, [p.OriginX, p.OriginY, p.OriginZ], [p.NormalX, p.NormalY, p.NormalZ], null, "Bound semantic plane", wires); break;
                    case ExactDatumFrameBinding f:
                        var o = new[] { f.OriginX, f.OriginY, f.OriginZ };
                        foreach (var (name, direction) in new[] { ("X", new[] { f.XAxisX, f.XAxisY, f.XAxisZ }), ("Y", new[] { f.YAxisX, f.YAxisY, f.YAxisZ }), ("Z", new[] { f.ZAxisX, f.ZAxisY, f.ZAxisZ }) })
                            Line(owner + ":" + name, owner, "Frame", [o, Offset(o, direction, 20)], "Bound semantic frame; 20 mm display axes", wires);
                        break;
                }
            foreach (var member in value.ExposedMembers.OrderBy(p => p.Key, StringComparer.Ordinal)) Visit(member.Value);
        }
        Visit(root);
        return wires;
    }

    private static double[] P(ConceptIrPoint3 p) => [p.X, p.Y, p.Z];
    private static double[] V(ConceptIrVector3 p) => [p.X, p.Y, p.Z];
    private static double[] Offset(double[] o, double[] d, double t) => [o[0] + d[0] * t, o[1] + d[1] * t, o[2] + d[2] * t];
    private static double[] Cross(double[] a, double[] b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
    private static double[] Unit(double[] v) { var length = Math.Sqrt(v.Sum(x => x * x)); return v.Select(x => x / length).ToArray(); }
    private static void Line(string id, string owner, string kind, double[][] points, string provenance, List<ConceptDisplayWire> wires)
    {
        var coordinates = points.SelectMany(p => p).ToArray();
        if (coordinates.Length >= 6 && coordinates.All(double.IsFinite)) wires.Add(new(id, owner, kind, coordinates, provenance));
    }
    private static void Point(string owner, double[] point, string provenance, List<ConceptDisplayWire> wires)
    {
        for (var axis = 0; axis < 3; axis++) { var d = new double[3]; d[axis] = 1; Line(owner + ":" + axis, owner, "Point", [Offset(point, d, -1), Offset(point, d, 1)], provenance, wires); }
    }
    private static void Axis(string owner, double[] origin, double[] direction, string provenance, List<ConceptDisplayWire> wires) =>
        Line(owner, owner, "Axis", [Offset(origin, Unit(direction), -20), Offset(origin, Unit(direction), 20)], provenance, wires);
    private static void Plane(string owner, double[] origin, double[] normal, double[]? hint, string provenance, List<ConceptDisplayWire> wires)
    {
        var n = Unit(normal);
        var u = Unit(Cross(hint ?? (Math.Abs(n[2]) < .9 ? [0, 0, 1] : [0, 1, 0]), n));
        var v = Cross(n, u);
        Line(owner, owner, "Plane", new[] { (-1, -1), (1, -1), (1, 1), (-1, 1), (-1, -1) }
            .Select(p => Offset(Offset(origin, u, p.Item1 * 20), v, p.Item2 * 20)).ToArray(), provenance + "; finite display guide", wires);
    }
    private static void Add(ConceptIrValue value, string owner, List<ConceptDisplayWire> wires)
    {
        switch (value)
        {
            case ConceptIrBox3Value b:
                var corners = Enumerable.Range(0, 8).Select(i => new[] { (i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z }).ToArray();
                for (var i = 0; i < 8; i++) foreach (var bit in new[] { 1, 2, 4 }) if ((i & bit) == 0)
                    Line(owner + $":{i}:{bit}", owner, "Box3", [corners[i], corners[i | bit]], value.Provenance, wires);
                break;
            case ConceptIrPlaneValue p: Plane(owner, P(p.Origin), V(p.Normal), p.OrientationHint is null ? null : V(p.OrientationHint), value.Provenance, wires); break;
            case ConceptIrAxisValue a: Axis(owner, P(a.Origin), V(a.Direction), value.Provenance, wires); break;
            case ConceptIrRegion2Value r:
                Line(owner, owner, "Region2", new[] { (r.MinU, r.MinV), (r.MaxU, r.MinV), (r.MaxU, r.MaxV), (r.MinU, r.MaxV), (r.MinU, r.MinV) }
                    .Select(p => Offset(Offset(P(r.Center), V(r.U), p.Item1), V(r.V), p.Item2)).ToArray(), value.Provenance, wires); break;
            case ConceptIrPoint3Value p: Point(owner, P(p.Point), value.Provenance, wires); break;
            case ConceptIrPointSetValue set: foreach (var p in set.Points) Point(owner + ":" + p.StableId, P(p.Point), p.Provenance, wires); break;
            case ConceptIrKeyedPointSetValue set:
                foreach (var p in set.Points.Where(p => p.Coordinates.Count == 3)) Point(owner + ":" + p.Key, p.Coordinates.ToArray(), p.Provenance, wires);
                break;
        }
    }
}
