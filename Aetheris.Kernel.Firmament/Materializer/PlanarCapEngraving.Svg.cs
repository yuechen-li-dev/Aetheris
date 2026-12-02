using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

public static partial class PlanarCapEngraving
{
    private static readonly Regex SvgTokens = new(@"[MLAZ]|[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant);

    internal static BrepBody EngraveSvg(BrepBody host, ConstructionPlane frame, string svg, (double U, double V) origin, double depth)
    {
        using var input = new StringReader(svg);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 65_536 });
        var root = XDocument.Load(reader).Root;
        XNamespace ns = "http://www.w3.org/2000/svg";
        if (root?.Name != ns + "svg" || root.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != "viewBox"))
            throw new ArgumentException("A maker mark needs an SVG root with millimetre coordinates.");
        var paths = root.Elements().ToArray();
        if (paths.Length is < 1 or > 32 || paths.Any(p => p.Name != ns + "path" || p.HasElements
            || p.Attribute("d") is null || p.Attributes().Any(a => a.Name != "d")))
            throw new ArgumentException("An engraving SVG needs 1–32 independent path outlines with no styling or transforms.");
        var profiles = paths.Select((path, i) => ParseMarkPath(path.Attribute("d")!.Value, $"Outline{i}", origin)).ToArray();
        for (var i = 0; i < profiles.Length; i++)
        for (var j = i + 1; j < profiles.Length; j++)
        {
            var first = profiles[i];
            var second = profiles[j];
            var a = first.Loops[0].Segments.Select(segment => segment.Geometry).ToArray();
            var b = second.Loops[0].Segments.Select(segment => segment.Geometry).ToArray();
            if (a.Any(x => b.Any(y => Intersect(x, y))) || !Outside(first, b[0]) || !Outside(second, a[0]))
                throw new ArgumentException("Engraving paths must bound disjoint pockets.");
        }
        var plane = new PlaneSurface(frame.Origin, frame.AxisZ, frame.AxisX);
        return BrepImportedEdgeFinish.EngravePlanarOutlines(host, plane, depth, profiles.Select(profile =>
            (IReadOnlyList<BrepImportedEdgeFinish.MarkSegment>)profile.Loops[0].Segments.Select(segment => ToMark(segment.Geometry)).ToArray()).ToArray());

        BrepImportedEdgeFinish.MarkSegment ToMark(LineArcProfileCurve2D curve)
        {
            ResolvedProfile2DValidator.Endpoints(curve, out var a, out var b);
            var start = frame.ToWorld(a);
            if (curve is LineArcCircularArc2D arc)
            {
                var center = frame.ToWorld(arc.Center);
                var normal = arc.SweepAngleRadians > 0d ? frame.AxisZ : Direction3D.Create(-frame.AxisZ.ToVector());
                return new(start, CurveGeometry.FromCircle(new(center, normal, arc.Radius, Direction3D.Create(start - center))), new(0d, double.Abs(arc.SweepAngleRadians)));
            }
            var displacement = frame.ToWorld(b) - start;
            return new(start, CurveGeometry.FromLine(new(start, Direction3D.Create(displacement))), new(0d, displacement.Length));
        }

        static bool Outside(ResolvedProfile2D profile, LineArcProfileCurve2D curve)
            => ResolvedProfile2DValidator.Endpoints(curve, out var start, out _)
                && ProfileArrangementBuilder.PointInProfile(profile, start) == ArrangementPointLocation.Outside;

        static bool Intersect(LineArcProfileCurve2D first, LineArcProfileCurve2D second)
        {
            var hits = ProfileArrangementBuilder.IntersectBounded(first, second);
            return hits.HasBoundedOverlap || hits.Intersections.Count > 0;
        }
    }

    private static ResolvedProfile2D ParseMarkPath(string text, string name, (double U, double V) origin)
    {
        var tokens = SvgTokens.Matches(text).Select(hit => hit.Value).ToArray();
        if (tokens.Length is < 8 or > 2048 || tokens[0] != "M" || tokens[^1] != "Z"
            || SvgTokens.Replace(text, "").Any(c => c != ',' && !char.IsWhiteSpace(c)))
            throw new ArgumentException("SVG paths must use closed absolute M, L, circular A and Z commands.");
        var index = 1;
        var first = Point();
        var at = first;
        var curves = new List<LineArcProfileCurve2D>();
        while (index < tokens.Length - 1)
        {
            var command = tokens[index++];
            switch (command)
            {
                case "L":
                    var next = Point();
                    curves.Add(new LineArcLineSegment2D(at, next));
                    at = next;
                    break;
                case "A":
                    var xRadius = Number();
                    var yRadius = Number();
                    var rotation = Number();
                    var large = Number();
                    var sweep = Number();
                    var end = Point();
                    if (xRadius <= 0d || xRadius != yRadius || rotation != 0d || large is not (0d or 1d) || sweep is not (0d or 1d))
                        throw new ArgumentException("The outline admits only circular SVG arcs with explicit flags.");
                    curves.Add(Arc(at, end, xRadius, large == 1d, positive: sweep == 0d));
                    at = end;
                    break;
                default:
                    throw new ArgumentException("SVG outline needs an explicit L or A before each segment.");
            }
        }
        if (at != first) curves.Add(new LineArcLineSegment2D(at, first));
        if (ResolvedProfile2DValidator.LoopArea(curves).Area < 0d)
            curves = curves.AsEnumerable().Reverse().Select(Reverse).ToList();
        for (var i = 0; i < curves.Count; i++)
        for (var j = i + 1; j < curves.Count; j++)
        {
            var hits = ProfileArrangementBuilder.IntersectBounded(curves[i], curves[j]);
            if (hits.HasBoundedOverlap || hits.Intersections.Any(hit =>
                !(j == i + 1 && hit.FirstParameter >= 1d - 1e-6 && hit.SecondParameter <= 1e-6)
                && !(i == 0 && j == curves.Count - 1 && hit.FirstParameter <= 1e-6 && hit.SecondParameter >= 1d - 1e-6)))
                throw new ArgumentException("SVG outline crosses or touches itself.");
        }
        var profile = new ResolvedProfile2D(name, "XY", [new("Outer", true, curves.Select((curve, i) =>
            new ResolvedProfileSegment2D($"Edge{i}", curve, new($"{name}.Edge{i}", name, "svg", "SvgOutline", "XY"))).ToArray())]);
        var valid = ResolvedProfile2DValidator.Validate(profile);
        if (!valid.IsValid) throw new ArgumentException(string.Join(" | ", valid.Diagnostics));
        return profile;

        double Number() => index < tokens.Length && double.TryParse(tokens[index++], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value : throw new ArgumentException("SVG outline coordinate or arc flag is missing or invalid.");
        (double X, double Y) Point() => (origin.U + Number(), origin.V - Number());
    }

    private static LineArcCircularArc2D Arc((double X, double Y) a, (double X, double Y) b, double radius, bool large, bool positive)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var chord = double.Hypot(dx, dy);
        if (chord <= 1e-8 || chord > 2d * radius + 1e-8) throw new ArgumentException("SVG circular arc chord does not fit its radius.");
        radius = double.Max(radius, chord / 2d);
        var offset = double.Sqrt(double.Max(0d, radius * radius - chord * chord / 4d)) * (large == positive ? -1d : 1d);
        var center = (X: (a.X + b.X) / 2d - dy * offset / chord, Y: (a.Y + b.Y) / 2d + dx * offset / chord);
        var start = double.Atan2(a.Y - center.Y, a.X - center.X);
        var sweep = double.Atan2(b.Y - center.Y, b.X - center.X) - start;
        if (positive && sweep < 0d) sweep += double.Tau;
        if (!positive && sweep > 0d) sweep -= double.Tau;
        return new(center, radius, start, sweep);
    }

    private static LineArcProfileCurve2D Reverse(LineArcProfileCurve2D curve) => curve switch
    {
        LineArcLineSegment2D line => new LineArcLineSegment2D(line.End, line.Start),
        LineArcCircularArc2D arc => arc with { StartAngleRadians = arc.StartAngleRadians + arc.SweepAngleRadians, SweepAngleRadians = -arc.SweepAngleRadians },
        _ => throw new ArgumentException("SVG outline curve is not supported.")
    };
}
