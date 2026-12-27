using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>Joins constant sections at shared bisector planes along a straight-segment path.</summary>
public static class MiterSweep
{
    private const double Tolerance = 1e-7;
    private static readonly Vector3D Vertical = new(0, 0, 1);

    public sealed record Route(string Name, string Path, string Section, int SegmentCount, double Length, BrepBody Body)
    {
        /// <summary>Miter at sharp corners, or Bend along a Path3.</summary>
        public string Join { get; init; } = "Miter";
    }

    /// <summary>A mitered sweep or one along a Path3. Null for a sweep of another kind.</summary>
    public static KernelResult<Route>? TryBuildSpatial(string source) => TryBuild(source) ?? Path3Sweep.TryBuild(source);

    public static KernelResult<Route>? TryBuild(string source)
    {
        if (!source.Contains("join", StringComparison.OrdinalIgnoreCase)) return null;
        source = FirmamentSourceSpelling.Normalize(source);
        var syntax = FirmamentSyntaxParser.Parse(source);
        var declarations = FirmamentV2Parser.MechanicalDeclarations(syntax.Document.Statements).ToArray();
        var sweeps = declarations.Where(d => d.Type.Name.Text == "Sweep").ToArray();
        if (!sweeps.Any(d => d.Body?.Statements.OfType<FieldSyntax>()
                .Any(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Join")) == true)) return null;
        if (!syntax.IsSuccess) return Fail(string.Join("; ", syntax.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        if (sweeps is not [var sweep] || sweep.Name is null || sweep.Body is null || sweep.Modifiers.Count > 0
            || sweep.Type.Arguments.Count > 0)
            return Fail("Use one named solid Sweep for a miter join.");
        var diagnostics = new List<string>();
        FirmamentV2Parser.BindMaterialDomainScope(syntax.Document, "Sweep", diagnostics);
        if (declarations.Any(d => d.Type.Name.Text == "Pmi")) return Fail("Miter sweeps do not export semantic PMI.");
        var values = new FirmamentCompileTimeValues(source);
        var fields = new FirmamentSyntaxFields(sweep, diagnostics, bind: values.NominalExpression);
        var join = fields.Word("Join");
        var pathName = fields.Word("Path");
        var profileName = fields.Word("Profile");
        var diameter = fields.Take("Diameter");
        var waypoints = fields.Take("Points");
        fields.Complete();
        if (diagnostics.Count > 0) return Fail(string.Join("; ", diagnostics));
        if (join != "Miter") return Fail("The supported Join policy is Miter.");
        if ((pathName is null) == (waypoints is null) || (profileName is null) == (diameter is null))
            return Fail("Specify one of Path or Points, and one of Profile or Diameter.");

        Point3D[] points;
        if (pathName is not null)
        {
            var pathDeclaration = FirmamentSyntaxTraversal.Declarations(syntax.Document)
                .FirstOrDefault(d => d.Type.Name.Text == "Path" && d.Name?.Text == pathName);
            var plane = pathDeclaration?.Clauses.FirstOrDefault(c => c.Kind == ClauseKind.On);
            if (plane is not null && FirmamentSyntaxValues.Reference(plane.Value) != "XY")
                return Fail("Use an XY Path, or 3D Points for a spatial circular sweep.");
            var path = ProfileAuthoringParser.ResolveConceptPathCore(source, pathName, out var errors, values);
            if (errors.Count > 0) return Fail(string.Join("; ", errors));
            if (path is null || path.Segments.Count == 0 || path.Segments.Any(s => s.Geometry is not LineArcLineSegment2D))
                return Fail("Miter joins require a path made of straight lines.");
            var lines = path.Segments.Select(segment => (LineArcLineSegment2D)segment.Geometry).ToArray();
            if (lines.Zip(lines.Skip(1)).Any(pair => (At(pair.First.End) - At(pair.Second.Start)).Length > Tolerance))
                return Fail("Path segments must be connected in traversal order.");
            points = lines.Select(line => At(line.Start)).Append(At(lines[^1].End)).ToArray();
        }
        else
        {
            if (profileName is not null) return Fail("A polygonal miter sweep uses an XY Path to orient its section.");
            if (waypoints is not SequenceSyntax { Kind: SequenceKind.List } list) return Fail("Points must be a list of 3D lengths.");
            points = new Point3D[list.Items.Count];
            for (var i = 0; i < points.Length; i++)
            {
                if (!FirmamentSyntaxValues.Vector(list.Items[i].Value, "mm", out var p)
                    || p is not [var x, var y, var z] || p.Any(value => !double.IsFinite(value)))
                    return Fail($"Points entry {i + 1} requires three finite lengths.");
                points[i] = new(x, y, z);
            }
        }

        (double X, double Y)[]? section = null;
        double reach;
        if (profileName is not null)
        {
            var profile = ProfileAuthoringParser.ResolveNamedProfileCore(source, profileName, new(StringComparer.Ordinal), out var errors, values);
            if (errors.Count > 0) return Fail(string.Join("; ", errors));
            if (profile is null || profile.Draft is not null || profile.Ends is not null || profile.Loops is not [{ IsOuter: true } outer]
                || outer.Segments.Any(s => s.Geometry is not LineArcLineSegment2D))
                return Fail("Use one outer polygonal Profile without draft.");
            var frame = profile.EffectiveConstructionPlane;
            var xy = ConstructionPlane.WorldXY;
            if (frame.Origin != xy.Origin || frame.AxisX != xy.AxisX || frame.AxisY != xy.AxisY)
                return Fail("Author the section in local XY so that the path can orient it at each run.");
            var validation = ResolvedProfile2DValidator.Validate(profile);
            if (!validation.IsValid) return Fail(string.Join("; ", validation.Diagnostics));
            section = outer.Segments.Select(s => ((LineArcLineSegment2D)s.Geometry).Start).ToArray();
            if (section.Select((p, i) => p.X * section[(i + 1) % section.Length].Y - p.Y * section[(i + 1) % section.Length].X).Sum() < 0)
                Array.Reverse(section);
            reach = section.Max(p => double.Abs(p.X));
        }
        else if (!FirmamentSyntaxValues.TryMeasure(diameter, "mm", out var width) || !double.IsFinite(width) || width <= 2 * Tolerance)
            return Fail("Diameter must be a positive finite length above the geometric tolerance.");
        else reach = width / 2;

        try
        {
            return Build(sweep.Name.Text, pathName ?? "Points", profileName ?? "Circle", points, section, reach);
        }
        catch (ArgumentException exception)
        {
            return Fail(exception.Message);
        }
    }

    private static KernelResult<Route> Build(string name, string path, string sectionName, Point3D[] centers,
        (double X, double Y)[]? section, double reach)
    {
        if (centers.Length < 2) return Fail("Use at least two path points.");
        var closed = (centers[0] - centers[^1]).Length <= Tolerance;
        if (closed && section is null) return Fail("Closed miter sweeps currently require a polygonal section.");
        if (closed) centers[^1] = centers[0];
        var runCount = centers.Length - 1;
        var stationCount = closed ? runCount : centers.Length;
        var deltas = centers.Zip(centers.Skip(1), (a, b) => b - a).ToArray();
        if (deltas.Any(d => d.Length <= Tolerance)) return Fail("Path runs must have positive length.");
        var axes = deltas.Select(delta => Direction3D.Create(delta).ToVector()).ToArray();
        var normals = new Vector3D[stationCount];
        var extensions = new double[stationCount];
        for (var i = 0; i < stationCount; i++)
        {
            var incoming = axes[(i + runCount - 1) % runCount];
            var outgoing = axes[i % runCount];
            var normal = !closed && i == 0 ? outgoing : !closed && i == runCount ? incoming : incoming + outgoing;
            if (normal.Length <= Tolerance) return Fail($"Path reverses at station {i + 1}.");
            normals[i] = Direction3D.Create(normal).ToVector();
            var direction = !closed && i == runCount ? incoming : outgoing;
            extensions[i] = reach * normals[i].Cross(direction).Length / normals[i].Dot(direction);
        }

        for (var i = 0; i < runCount; i++)
        {
            var next = (i + 1) % stationCount;
            var startSlope = normals[i] / normals[i].Dot(axes[i]);
            var endSlope = normals[next] / normals[next].Dot(axes[i]);
            if (deltas[i].Length - reach * (startSlope - endSlope).Length <= Tolerance)
                return Fail($"Miter cuts meet inside the section on run {i + 1}. Reduce the section or lengthen this run.");
            // Bound each obliquely cut run by its extended centerline and the
            // section's lateral reach to reject possible nonadjacent contact.
            for (var j = i + 2; j < runCount; j++)
            {
                if (closed && i == 0 && j == runCount - 1) continue;
                var right = (j + 1) % stationCount;
                var distance = WireFormBRepMaterializer.SegmentDistance(
                    centers[i] - axes[i] * extensions[i], centers[next] + axes[i] * extensions[next],
                    centers[j] - axes[j] * extensions[j], centers[right] + axes[j] * extensions[right]);
                if (distance <= 2 * reach + Tolerance) return Fail($"Miter runs {i + 1} and {j + 1} do not have sufficient nonadjacent clearance.");
            }
        }

        var faces = section is null ? CircularFaces() : PolygonalFaces(section);
        var built = BoundaryComposeMaterializer.Build(new(name, faces));
        return built.IsSuccess
            ? KernelResult<Route>.Success(new(name, path, sectionName, runCount, deltas.Sum(d => d.Length), built.Value.Body))
            : KernelResult<Route>.Failure(built.Diagnostics);

        List<BoundaryComposeFace> PolygonalFaces((double X, double Y)[] polygon)
        {
            var rings = new Point3D[stationCount][];
            for (var i = 0; i < stationCount; i++)
            {
                var direction = axes[int.Min(i, runCount - 1)];
                var right = direction.Cross(Vertical);
                var n = normals[i];
                rings[i] = polygon.Select(p => centers[i] + right * p.X + Vertical * p.Y
                    - direction * (n.Dot(right) * p.X / n.Dot(direction))).ToArray();
            }
            var result = new List<BoundaryComposeFace>();
            for (var run = 0; run < runCount; run++)
            {
                var a = rings[run];
                var b = rings[(run + 1) % stationCount];
                for (var j = 0; j < a.Length; j++)
                {
                    var k = (j + 1) % a.Length;
                    var side = a[j] - a[k];
                    result.Add(Plane($"Run{run + 1}.Side{j + 1}", [a[k], a[j], b[j], b[k]], side.Cross(axes[run])));
                }
            }
            if (!closed)
            {
                result.Add(Plane("Start", rings[0], -axes[0]));
                result.Add(Plane("End", rings[^1].Reverse().ToArray(), axes[^1]));
            }
            return result;
        }

        List<BoundaryComposeFace> CircularFaces()
        {
            // A seam generator follows each run and reflects across the bisector at a joint.
            var radial = Perpendicular(axes[0]);
            var rings = new BoundaryEdge[stationCount];
            for (var i = 0; i < stationCount; i++)
            {
                var incoming = axes[int.Max(0, i - 1)];
                var normal = normals[i];
                var cosine = normal.Dot(incoming);
                if (normal.Cross(incoming).Length <= Tolerance)
                {
                    rings[i] = BoundaryEdge.Circle($"Rim{i}", new(centers[i], Direction3D.Create(normal), reach, Direction3D.Create(radial)));
                    continue;
                }
                var major = Direction3D.Create(incoming - normal * cosine);
                var minor = normal.Cross(major.ToVector());
                var ellipse = new Ellipse3Curve(centers[i], Direction3D.Create(normal), reach / cosine, reach, major);
                var projection = radial - incoming * (radial.Dot(normal) / cosine);
                var start = double.Atan2(projection.Dot(minor), projection.Dot(major.ToVector()) * cosine);
                var vertex = ellipse.Evaluate(start);
                rings[i] = new($"Rim{i}", CurveGeometry.FromEllipse(ellipse), new(start, start + double.Tau), vertex, vertex);
                radial -= normal * (2 * radial.Dot(normal));
            }

            var result = new List<BoundaryComposeFace>();
            for (var i = 0; i < runCount; i++)
            {
                var start = rings[i];
                var end = rings[(i + 1) % stationCount];
                var delta = end.Start - start.Start;
                var offset = start.Start - centers[i];
                var reference = Direction3D.Create(offset - axes[i] * offset.Dot(axes[i]));
                var seam = new BoundaryEdge(null, CurveGeometry.FromLine(new(start.Start, Direction3D.Create(delta))),
                    new(0, delta.Length), start.Start, end.Start);
                var wall = SurfaceGeometry.FromCylinder(new CylinderSurface(centers[i], Direction3D.Create(axes[i]), reach, reference));
                result.Add(new($"Run{i + 1}", path, wall, [], [start.Forward, seam.Forward, end.Backward, seam.Backward]));
            }
            if (!closed)
            {
                result.Add(Cap("Start", 0, -axes[0], rings[0].Backward));
                result.Add(Cap("End", stationCount - 1, axes[^1], rings[^1].Forward));
            }
            return result;

            BoundaryComposeFace Cap(string role, int i, Vector3D outward, BoundaryUse use) => new(role, path,
                SurfaceGeometry.FromPlane(new PlaneSurface(centers[i], Direction3D.Create(outward),
                    Direction3D.Create(rings[i].Start - centers[i]))), [], [use]);
        }

        BoundaryComposeFace Plane(string role, Point3D[] perimeter, Vector3D normal) => new(role, path,
            SurfaceGeometry.FromPlane(new PlaneSurface(perimeter[0], Direction3D.Create(normal),
                Direction3D.Create(perimeter[1] - perimeter[0]))), perimeter);
    }

    private static Point3D At((double X, double Y) p) => new(p.X, p.Y, 0);

    private static Vector3D Perpendicular(Vector3D direction) => Direction3D.Create(direction.Cross(
        double.Abs(direction.Dot(Vertical)) < 0.9 ? Vertical : new Vector3D(1, 0, 0))).ToVector();

    private static KernelResult<Route> Fail(string message) => KernelResult<Route>.Failure([new(
        KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, "firmament-sweep-miter: " + message, "FirmamentV2.Sweep")]);
}
