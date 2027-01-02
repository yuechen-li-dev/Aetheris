using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Drawing;

/// <summary>How a requirement is checked. Each has things it cannot reach and a tolerance below which it says nothing.</summary>
public enum DrawingGage { Ruler, Caliper, Micrometer, DepthGage, HeightGage, PinGage, AOI, Optical, CMM, GoGage, ForceGage, Visual }

/// <summary>Which parts are checked: a few of the first ones, some of every lot, or all.</summary>
public enum DrawingInspectionStage { FirstArticle, Sample, Every }

/// <summary>What lies between the two ends of a dimension: material, air, or a step seen from one side.</summary>
internal enum DrawingSpanKind { Outside, Inside, Step }

/// <param name="Finest">The smallest total tolerance, in millimetres, the tool can judge: about ten times what it resolves in
/// practice. Usual shop values, which a drawing can override for its own shop.</param>
/// <param name="Value">Whether it gives a number. A capability study needs one; go or no-go is not enough.</param>
/// <param name="Automatic">Whether it can look at every part at line speed.</param>
internal sealed record DrawingGageRule(DrawingGage Gage, double Finest, bool Value, bool Automatic, int Stations, string Reading)
{
    internal static IReadOnlyDictionary<DrawingGage, DrawingGageRule> Usual { get; } = new DrawingGageRule[]
    {
        new(DrawingGage.Ruler, 1, true, false, int.MaxValue, "RULER"), new(DrawingGage.Caliper, .2, true, false, int.MaxValue, "CALIPER"),
        new(DrawingGage.Micrometer, .04, true, false, int.MaxValue, "MICROMETER"), new(DrawingGage.DepthGage, .2, true, false, int.MaxValue, "DEPTH GAGE"),
        new(DrawingGage.HeightGage, .1, true, false, int.MaxValue, "HEIGHT GAGE"), new(DrawingGage.PinGage, .03, false, false, int.MaxValue, "PIN GAGE"),
        // One machine on the line looks at one dimension.
        new(DrawingGage.AOI, .05, true, true, 1, "AOI"), new(DrawingGage.Optical, .03, true, false, int.MaxValue, "OPTICAL"), new(DrawingGage.CMM, .03, true, false, int.MaxValue, "CMM"),
        new(DrawingGage.GoGage, 0, false, true, int.MaxValue, "GO GAGE"), new(DrawingGage.ForceGage, 0, true, false, int.MaxValue, "FORCE GAGE"), new(DrawingGage.Visual, 0, false, true, int.MaxValue, "VISUAL"),
    }.ToDictionary(r => r.Gage);
}

/// <summary>The solids of a drawing as something to touch: where a line meets their surface, and what is free to reach it.</summary>
internal sealed class DrawingTouch
{
    private readonly List<(Point3D A, Vector3D U, Vector3D V)> triangles = [];
    private readonly Vector3D low, high;

    internal DrawingTouch(IEnumerable<DrawingProjectionBody> bodies)
    {
        var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue }; var max = new[] { double.MinValue, double.MinValue, double.MinValue };
        foreach (var body in bodies)
        {
            var mesh = body.Mesh(section: true);
            if (!mesh.IsSuccess) throw new InvalidOperationException("drawing-measure-unreadable: The solid could not be meshed, so no dimension can be checked against it.");
            foreach (var patch in mesh.Value.FacePatches)
                for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
                {
                    var (a, b, c) = (patch.Positions[patch.TriangleIndices[i]], patch.Positions[patch.TriangleIndices[i + 1]], patch.Positions[patch.TriangleIndices[i + 2]]);
                    triangles.Add((a, b - a, c - a));
                    foreach (var p in new[] { a, b, c }) for (var k = 0; k < 3; k++) { var v = k == 0 ? p.X : k == 1 ? p.Y : p.Z; min[k] = Math.Min(min[k], v); max[k] = Math.Max(max[k], v); }
                }
        }
        (low, high) = (new(min[0], min[1], min[2]), new(max[0], max[1], max[2]));
    }

    internal double Extreme(Vector3D direction) => new[] { low.X, high.X }.SelectMany(x => new[] { low.Y, high.Y }.SelectMany(y => new[] { low.Z, high.Z }.Select(z => new Vector3D(x, y, z).Dot(direction)))).Max();

    private IEnumerable<double> Hits(Point3D from, Vector3D along)
    {
        foreach (var (a, u, v) in triangles)
        {
            var p = along.Cross(v); var det = u.Dot(p);
            if (Math.Abs(det) < 1e-14) continue;
            var s = from - a; var x = s.Dot(p) / det;
            if (x < -1e-9 || x > 1 + 1e-9) continue;
            var q = s.Cross(u); var y = along.Dot(q) / det;
            if (y < -1e-9 || x + y > 1 + 1e-9) continue;
            yield return v.Dot(q) / det;
        }
    }

    internal bool Free(Point3D from, Vector3D along) => !Hits(from, along).Any(t => t > 1e-6);

    /// <summary>Counts crossings along a line that no face of a made part is likely to contain.</summary>
    internal bool Inside(Point3D p)
    {
        var skew = new Vector3D(.5377, .6131, .5789);
        var hits = Hits(p, skew).Where(t => t > 1e-9).Order().ToArray(); var count = 0; var last = double.NegativeInfinity;
        // A line through the edge of two triangles meets both.
        foreach (var t in hits) { if (t - last > 1e-9) count++; last = t; }
        return count % 2 == 1;
    }

    /// <summary>The surface nearest to a point along an axis, and on which side of it the air is.</summary>
    internal (Point3D At, int Air)? Snap(Point3D near, Vector3D axis, double reach)
    {
        // A hair to the side, so the line does not run inside a wall or along a seam.
        var aside = new Vector3D(axis.Y, axis.Z, axis.X) * 1.3e-5 + new Vector3D(axis.Z, axis.X, axis.Y) * 2.1e-5;
        var hits = Hits(near + aside, axis).Where(t => Math.Abs(t) <= reach).OrderBy(Math.Abs).ToArray();
        if (hits.Length == 0) return null;
        var at = near + axis * hits[0]; const double off = 2e-4;
        var (before, after) = (Inside(at + aside - axis * off), Inside(at + aside + axis * off));
        return before == after ? null : (at, before ? 1 : -1);
    }

    /// <summary>A way for both jaws of a tool to come at a dimension from one side, or null if something is always in the way.</summary>
    internal Vector3D? JawPath(Point3D a, int airA, Point3D b, int airB, Vector3D axis)
    {
        var u = Math.Abs(axis.Z) > .9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 0, 1); var v = axis.Cross(u);
        foreach (var k in Enumerable.Range(0, 16))
        {
            // Square to the view first: that is how a hand comes in.
            var angle = Math.PI / 8 * ((k % 4) * 4 + k / 4) + 1e-4; var way = u * Math.Cos(angle) + v * Math.Sin(angle);
            bool Clear(Point3D p, int air) => new[] { .05, .3 }.All(depth => Free(p + axis * (air * depth), way));
            if (Clear(a, airA) && Clear(b, airB)) return way;
        }
        return null;
    }
}
