using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Kernel.Firmament.Materializer;

public static class CubicCircularSweep
{
    public sealed record Definition(string Name, FirmamentEquationCurve Path, double Diameter);
    internal sealed record SweptBody(string Name, string Path, double Diameter, BrepBody Body);

    public static KernelResult<Definition>? TryParse(string source, IReadOnlyList<FirmamentEquationCurve> curves)
    {
        var syntax = FirmamentSyntaxParser.Parse(FirmamentSourceSpelling.Normalize(source));
        var declarations = FirmamentV2Parser.MechanicalDeclarations(syntax.Document.Statements).ToArray();
        var sweeps = declarations.Where(d => d.Type.Name.Text == "Sweep").ToArray();
        if (sweeps is not [var sweep] || sweep.Name is null || sweep.Body is null) return null;
        var diagnostics = new List<string>();
        var fields = new FirmamentSyntaxFields(sweep, diagnostics);
        var path = fields.Reference("Path");
        if (curves.SingleOrDefault(curve => curve.Name == path) is not { } spine) return null;
        if (!syntax.IsSuccess) return Fail<Definition>(syntax.Diagnostics[0].Message);
        FirmamentV2Parser.BindMaterialDomainScope(syntax.Document, "Sweep", diagnostics);
        var diameter = fields.Number("Diameter", "mm");
        fields.Complete();
        if (diagnostics.Count > 0) return Fail<Definition>(string.Join(" | ", diagnostics));
        if (sweep.Type.Arguments.Count != 0 || declarations.Any(d => d.Type.Name.Text == "Pmi")
            || spine is not { ElementType: "Point3", Closed: false, Representation: "Exact", Segments: [var span] }
            || span is not { Kind: "CubicBezier", Controls.Count: 4 } || !double.IsFinite(diameter) || diameter <= 0d)
            return Fail<Definition>("Use one open exact cubic Curve3 and a positive Diameter.");

        return KernelResult<Definition>.Success(new(sweep.Name.Text, spine, diameter));
    }

    internal static KernelResult<SweptBody> Build(Definition definition)
    {
        var (name, spine, diameter) = definition;
        var path = spine.StableId;
        var controls = spine.Segments[0].Controls.Select(p => new Point3D(p[0], p[1], p[2])).ToArray();
        const double fitTolerance = 5e-8d;
        var radius = diameter / 2d;
        var curve = new BSpline3Curve(3, controls, [4, 4], [0d, 1d], "UNSPECIFIED", false, false, "UNSPECIFIED");
        const int checkCount = 256;
        var positions = new Point3D[checkCount + 1];
        var tangents = new Vector3D[checkCount + 1];
        for (var i = 0; i <= checkCount; i++)
        {
            var t = i / (double)checkCount;
            var velocity = curve.EvaluateTangent(t);
            if (!velocity.TryNormalizeNonzero(out var direction)
                || radius * velocity.Cross(curve.EvaluateSecondDerivative(t)).Length >= 0.99d * double.Pow(velocity.Length, 3d))
                return Fail<SweptBody>("The section radius must stay below the sampled centerline bend radius.");
            tangents[i] = direction;
            positions[i] = curve.Evaluate(t);
        }
        // A station disk can be separated from another by either station
        // plane. Test both projections, accounting for the tilted disk.
        for (var i = 0; i < checkCount; i++)
        for (var j = i + 1; j <= checkCount; j++)
        {
            var chord = positions[j] - positions[i];
            var span = radius * tangents[i].Cross(tangents[j]).Length;
            if (double.Max(chord.Dot(tangents[i]), chord.Dot(tangents[j])) <= span)
                return Fail<SweptBody>("A pair of sampled sections cannot be separated.");
        }
        Vector3D[] axes = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
        var reference = axes.MaxBy(axis => tangents.Min(tangent => axis.Cross(tangent).LengthSquared));
        if (tangents.Min(tangent => reference.Cross(tangent).LengthSquared) < 0.0625d)
            return Fail<SweptBody>("The path turns too far for a single section chart.");

        BSpline3Curve center = default;
        BSpline3Curve xRail = default;
        BSpline3Curve yRail = default;
        var fit = false;
        var unit = new ParameterInterval(0d, 1d);
        for (var spans = 16; spans <= 256 && !fit; spans *= 2)
        {
            center = Fit(t => (curve.Evaluate(t), curve.EvaluateTangent(t)), spans);
            xRail = Fit(t => FrameCurve(t, first: true), spans);
            yRail = Fit(t => FrameCurve(t, first: false), spans);
            fit = Enumerable.Range(0, 4 * spans).All(i =>
            {
                var t = (i + 0.5d) / (4d * spans);
                return (xRail.Evaluate(t) - FrameCurve(t, true).Point).Length
                    + (yRail.Evaluate(t) - FrameCurve(t, false).Point).Length <= fitTolerance;
            });
        }
        if (!fit) return Fail<SweptBody>("The section frame did not fit within the bounded spline budget.");

        // The angular spline is a quintic Hermite fit to cos/sin. Bound its
        // error by the sixth derivative before creating the control net.
        var angularSpans = (int)double.Ceiling(double.Pow(radius * double.Pow(double.Pi / 2d, 6d) / (46080d * fitTolerance), 1d / 6d));
        if (angularSpans is < 1 or > 64) return Fail<SweptBody>("The circular section exceeds the angular fit budget.");
        var angles = Enumerable.Range(0, angularSpans + 1).Select(i => i / (double)angularSpans).ToArray();
        var quarter = BoundaryComposePlanner.FitQuinticBoundary(angles, t =>
        {
            var sweep = double.Pi / 2d;
            var (sin, cos) = t == 0d ? (0d, 1d) : t == 1d ? (1d, 0d) : double.SinCos(t * sweep);
            return (new(cos, sin, 0d), new(-sin * sweep, cos * sweep, 0d), new(-cos * sweep * sweep, -sin * sweep * sweep, 0d));
        });
        var nets = Enumerable.Range(0, 4).Select(q => center.ControlPoints.Select((p, i) =>
            quarter.ControlPoints.Select(a => At(p, xRail.ControlPoints[i], yRail.ControlPoints[i], q, a.X, a.Y)).ToArray()).ToArray()).ToArray();
        var longitudinal = nets.Select((net, q) => SplineEdge($"Seam[{q}]", net.Select(row => row[0]).ToArray(),
            center.KnotValues.ToArray(), center.KnotMultiplicities.ToArray(), 3)).ToArray();
        var start = nets.Select(net => SectionEdge(net[0])).ToArray();
        var end = nets.Select(net => SectionEdge(net[^1])).ToArray();
        var faces = nets.Select((net, q) => RectangularPatch($"Wall[{q}]", path,
            SurfaceGeometry.FromBSplineSurfaceWithKnots(new(3, 5, net, "UNSPECIFIED", false, false, false,
                center.KnotMultiplicities, quarter.KnotMultiplicities, center.KnotValues, quarter.KnotValues, "UNSPECIFIED")),
            longitudinal[q], longitudinal[(q + 1) % 4], start[q], end[q], reversed: true)).ToList();
        faces.Add(new("Start", path, SurfaceGeometry.FromPlane(new(positions[0], Direction3D.Create(-tangents[0]),
            Direction3D.Create(xRail.ControlPoints[0] - Point3D.Origin))), [], start.Reverse().Select(edge => edge.Backward).ToArray()));
        faces.Add(new("End", path, SurfaceGeometry.FromPlane(new(positions[^1], Direction3D.Create(tangents[^1]),
            Direction3D.Create(xRail.ControlPoints[^1] - Point3D.Origin))), [], end.Select(edge => edge.Forward).ToArray()));
        var built = BoundaryComposeMaterializer.Build(new(name, faces));
        return built.IsSuccess ? KernelResult<SweptBody>.Success(new(name, path, diameter, built.Value.Body))
            : KernelResult<SweptBody>.Failure(built.Diagnostics);

        BoundaryEdge SectionEdge(Point3D[] points) => SplineEdge(null, points, quarter.KnotValues.ToArray(), quarter.KnotMultiplicities.ToArray(), 5);

        BSpline3Curve Fit(Func<double, (Point3D Point, Vector3D Tangent)> sample, int spans) =>
            BoundaryComposePlanner.FitBoundaryTrim(unit, sample(0d).Point, sample(1d).Point, spans, sample);

        (Point3D Point, Vector3D Tangent) FrameCurve(double t, bool first)
        {
            var velocity = curve.EvaluateTangent(t);
            var tangent = velocity * (1d / velocity.Length);
            var acceleration = curve.EvaluateSecondDerivative(t);
            var tangentRate = (acceleration - tangent * tangent.Dot(acceleration)) * (1d / velocity.Length);
            var raw = reference.Cross(tangent);
            var x = raw * (1d / raw.Length);
            var rawRate = reference.Cross(tangentRate);
            var xRate = (rawRate - x * x.Dot(rawRate)) * (1d / raw.Length);
            var position = first ? x : tangent.Cross(x);
            var rate = first ? xRate : tangentRate.Cross(x) + tangent.Cross(xRate);
            return (Point3D.Origin + position * radius, rate * radius);
        }

        static Point3D At(Point3D center, Point3D x, Point3D y, int quarter, double cos, double sin)
        {
            var xr = x - Point3D.Origin;
            var yr = y - Point3D.Origin;
            return quarter switch
            {
                0 => center + xr * cos + yr * sin,
                1 => center + yr * cos - xr * sin,
                2 => center - xr * cos - yr * sin,
                _ => center - yr * cos + xr * sin
            };
        }
    }

    private static KernelResult<T> Fail<T>(string message) => KernelResult<T>.Failure(
        [new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
            "firmament-sweep-cubic-path: " + message, "FirmamentV2.Sweep")]);
}
