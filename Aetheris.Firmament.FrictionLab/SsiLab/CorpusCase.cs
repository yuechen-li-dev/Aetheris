using System.Diagnostics;
using System.Text.Json;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;

namespace Aetheris.Firmament.FrictionLab.SsiLab;

// One process per case. Only the grader reads truth and expected geometry.
internal static class CorpusCase
{
    public static int Run(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("Usage: ssi-case <case.json> <output.json>");
            return 2;
        }

        using var input = JsonDocument.Parse(File.ReadAllBytes(args[1]));
        var sides = input.RootElement.GetProperty("surfaces");
        var a = Read(sides[0]);
        var b = Read(sides[1]);
        var clock = Stopwatch.StartNew();
        var result = a is null || b is null
            ? new SurfaceIntersectionResult("a", "b", SurfaceIntersectionClassification.Unsupported, [], null,
                ["No bounded intersector for this support family."])
            : BoundedSurfaceIntersector.Intersect(new("a", a.Geometry, a.Bounds, "b", b.Geometry, b.Bounds, 1e-6, 1e-6));
        clock.Stop();

        var disposition = result.Classification switch
        {
            SurfaceIntersectionClassification.Unsupported => "unsupported",
            SurfaceIntersectionClassification.Ambiguous or SurfaceIntersectionClassification.NumericalFailure => "refused",
            SurfaceIntersectionClassification.TangentContact or SurfaceIntersectionClassification.CoincidentRegion => "classification-only",
            _ => "answered"
        };
        var output = new
        {
            status = disposition == "answered" ? 1000 : -1,
            status_name = result.Classification.ToString(),
            disposition,
            diagnostics = result.Diagnostics,
            time_ms = clock.Elapsed.TotalMilliseconds,
            curves = result.Branches.Select(branch => Sample(branch, a!, b!))
        };
        using var file = File.Create(args[2]);
        JsonSerializer.Serialize(file, output);
        return 0;
    }

    private static object Sample(SurfaceIntersectionBranch edge, Side a, Side b)
    {
        const int count = 4001;
        var xyz = new double[count][];
        var uv1 = new double[count][];
        var uv2 = new double[count][];
        var s1 = new double[count][];
        var s2 = new double[count][];
        var curve = edge.Curve3D;
        var interval = edge.CurveDomain;
        for (var i = 0; i < count; i++)
        {
            var t = i == count - 1 ? interval.End : interval.Start + (interval.End - interval.Start) * i / (count - 1);
            var point = curve.Line3?.Evaluate(t) ?? curve.Circle3?.Evaluate(t)
                ?? curve.Ellipse3?.Evaluate(t) ?? curve.BSpline3!.Value.Evaluate(t);
            var p = edge.PcurveOnA.Evaluate(t);
            var q = edge.PcurveOnB.Evaluate(t);
            xyz[i] = [point.X, point.Y, point.Z];
            uv1[i] = [p.U, p.V];
            uv2[i] = [q.U, q.V];
            s1[i] = a.Lift(p.U, p.V);
            s2[i] = b.Lift(q.U, q.V);
        }
        return new { type = "CROSSING", xyz, uv1, uv2, s1_at_uv = s1, s2_at_uv = s2 };
    }

    private sealed record Side(SurfaceGeometry Geometry, SurfaceParameterDomain Bounds)
    {
        public double[] Lift(double u, double v)
        {
            var p = Geometry.Plane?.Evaluate(u, v) ?? Geometry.Cylinder?.Evaluate(u, v)
                ?? Geometry.BSplineSurfaceWithKnots!.Evaluate(u, v);
            return [p.X, p.Y, p.Z];
        }
    }

    private static Side? Read(JsonElement s)
    {
        static double[] Values(JsonElement list) => list.EnumerateArray().Select(x => x.GetDouble()).ToArray();
        static Point3D Point(JsonElement v) => new(v[0].GetDouble(), v[1].GetDouble(), v[2].GetDouble());
        static Vector3D Vector(JsonElement v) => new(v[0].GetDouble(), v[1].GetDouble(), v[2].GetDouble());
        SurfaceParameterDomain Domain(double[] u, double[] v) =>
            s.TryGetProperty("domain", out var box)
                ? new(box[0].GetDouble(), box[1].GetDouble(), box[2].GetDouble(), box[3].GetDouble())
                : new(u[0], u[^1], v[0], v[^1]);

        var kind = s.GetProperty("type").GetString();
        if (kind == "nurbs")
        {
            // Control points are Cartesian, v runs fastest. Unit weights give a polynomial patch.
            var nv = s.GetProperty("nv").GetInt32();
            var degree = s.GetProperty("degree");
            var net = s.GetProperty("points").EnumerateArray().Select(Point).Chunk(nv).ToArray();
            var weights = Values(s.GetProperty("weights"));
            var u = Values(s.GetProperty("knots_u"));
            var v = Values(s.GetProperty("knots_v"));
            static int[] Counts(double[] k) => k.GroupBy(x => x).Select(g => g.Count()).ToArray();
            var patch = new BSplineSurfaceWithKnots(degree[0].GetInt32(), degree[1].GetInt32(), net,
                "UNSPECIFIED", false, false, false, Counts(u), Counts(v), u.Distinct().ToArray(),
                v.Distinct().ToArray(), "UNSPECIFIED", weights.All(w => w == 1) ? null : weights.Chunk(nv).ToArray());
            return new(SurfaceGeometry.FromBSplineSurfaceWithKnots(patch), Domain(u, v));
        }
        if (kind is not ("plane" or "cylinder")) return null;
        var origin = Point(s.GetProperty("origin"));
        var x = Vector(s.GetProperty("xaxis"));
        var normal = Direction3D.Create(x.Cross(Vector(s.GetProperty("yaxis"))));
        var first = Direction3D.Create(x);
        if (kind == "plane")
            return new(SurfaceGeometry.FromPlane(new PlaneSurface(origin, normal, first)),
                Domain(Values(s.GetProperty("u")), Values(s.GetProperty("v"))));

        var angles = Values(s.GetProperty("angle")).Select(double.DegreesToRadians).ToArray();
        return new(SurfaceGeometry.FromCylinder(new CylinderSurface(origin, normal, s.GetProperty("radius").GetDouble(), first)),
            Domain(angles, Values(s.GetProperty("height"))));
    }
}
