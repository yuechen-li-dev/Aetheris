using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>Rolling-ball contact between an affine-XY bicubic graph and its south plane.</summary>
internal sealed class PatchStockRound(Point3D[][] controls, double floor, double radius)
{
    internal const double FitTolerance = 5e-8;
    private const int RailDegree = 9;
    private const int SectionDegree = 8;
    private const double RootTolerance = 1e-12;
    private readonly Point3D _origin = controls[0][0];
    private readonly double _width = controls[^1][0].X - controls[0][0].X;
    private readonly double _depth = controls[0][^1].Y - controls[0][0].Y;

    internal (BSplineSurfaceWithKnots Roof, BSplineSurfaceWithKnots Blend)? Fit()
    {
        var minimumThickness = controls.SelectMany(row => row).Min(point => point.Z - floor);
        if (!(radius > 1e-7 && radius < double.Min(minimumThickness, double.Min(_width, _depth) / 4d)))
            return null;

        var along = new BernsteinInterpolation(RailDegree);
        var acrossRoof = new BernsteinInterpolation(3);
        var acrossBlend = new BernsteinInterpolation(SectionDegree);
        var roofControls = new List<Point3D[]>();
        var blendControls = new List<Point3D[]>();
        var knots = new List<double> { 0d };
        if (!Append(0d, 1d, 0)) return null;
        var multiplicities = Enumerable.Repeat(RailDegree, knots.Count).ToArray();
        multiplicities[0] = multiplicities[^1] = RailDegree + 1;
        return (Surface(roofControls, 3), Surface(blendControls, SectionDegree));

        BSplineSurfaceWithKnots Surface(List<Point3D[]> net, int degreeV) =>
            new(RailDegree, degreeV, net, "UNSPECIFIED", false, false, false,
                multiplicities, [degreeV + 1, degreeV + 1], knots.ToArray(), [0d, 1d], "UNSPECIFIED");

        bool Append(double from, double to, int depth)
        {
            var roof = FitPanel(from, to, along, acrossRoof, RoofAt);
            var blend = FitPanel(from, to, along, acrossBlend, BlendAt);
            if (roof is null || blend is null) return false;
            for (var i = 0; i < blend.Length; i++)
            {
                blend[i][0] = blend[i][0] with { Y = _origin.Y };
                blend[i][1] = blend[i][1] with { Y = _origin.Y };
                blend[i][^1] = roof[i][0];
                roof[i][^1] = roof[i][^1] with { Y = controls[0][^1].Y };
            }
            if (!Qualified(roof, from, to, RoofAt) || !Qualified(blend, from, to, BlendAt))
            {
                var middle = (from + to) / 2d;
                return depth < 5 && Append(from, middle, depth + 1) && Append(middle, to, depth + 1);
            }
            roofControls.AddRange(roof.Skip(roofControls.Count == 0 ? 0 : 1));
            blendControls.AddRange(blend.Skip(blendControls.Count == 0 ? 0 : 1));
            knots.Add(to);
            return true;
        }
    }

    private Point3D? RoofAt(double u, double t)
    {
        if (Contact(u) is not { } contact) return null;
        var v = contact.V + (1d - contact.V) * t;
        return new(_origin.X + _width * u, _origin.Y + _depth * v, HeightJet(u, v).Height);
    }

    private Point3D? BlendAt(double station, double t)
    {
        // The parameter is physical X. Solve on a continuation of the roof
        // so that both blend ends are trimmed by the actual X end planes.
        var u = station;
        for (var i = 0; i < 32; i++)
        {
            if (Contact(u) is not { } contact) return null;
            var normal = contact.Normal;
            var angle = double.Acos(double.Clamp(-normal.Y, -1d, 1d));
            var transverse = double.Sin(angle);
            if (!(transverse > 0.5d)) return null;
            var sweep = t * angle;
            var factor = double.Sin(sweep) / transverse - 1d;
            var next = station - radius * normal.X * factor / _width;
            if (double.Abs(next - u) <= RootTolerance)
                return new(_origin.X + _width * station, _origin.Y + radius * (1d - double.Cos(sweep)),
                    contact.Height + radius * normal.Z * factor);
            if (double.Abs(next - station) > radius / _width) return null;
            u = next;
        }
        return null;
    }

    private (double V, double Height, Vector3D Normal)? Contact(double u)
    {
        // The ball center must be one radius north of the wall. Its other
        // constraint is the inward normal offset of the roof.
        var v = radius / _depth;
        for (var i = 0; i < 32; i++)
        {
            var (height, dx, dy) = HeightJet(u, v);
            if (!(new Vector3D(-dx, -dy, 1d)).TryNormalize(out var normal)) return null;
            var next = radius * (1d + normal.Y) / _depth;
            if (double.Abs(next - v) <= RootTolerance) return (v, height, normal);
            v = next;
        }
        return null;
    }

    private (double Height, double Dx, double Dy) HeightJet(double u, double v)
    {
        Span<double> bu = stackalloc double[4];
        Span<double> bv = stackalloc double[4];
        Span<double> du = stackalloc double[4];
        Span<double> dv = stackalloc double[4];
        CubicBasis(u, bu, du);
        CubicBasis(v, bv, dv);
        var z = 0d;
        var dx = 0d;
        var dy = 0d;
        for (var i = 0; i < 4; i++)
        for (var j = 0; j < 4; j++)
        {
            var height = controls[i][j].Z - _origin.Z;
            z += bu[i] * bv[j] * height;
            dx += du[i] * bv[j] * height;
            dy += bu[i] * dv[j] * height;
        }
        return (_origin.Z + z, dx / _width, dy / _depth);
    }

    private static void CubicBasis(double t, Span<double> basis, Span<double> derivative)
    {
        var s = 1d - t;
        basis[0] = s * s * s;
        basis[1] = 3d * t * s * s;
        basis[2] = 3d * t * t * s;
        basis[3] = t * t * t;
        derivative[0] = -3d * s * s;
        derivative[1] = 3d * s * (s - 2d * t);
        derivative[2] = 3d * t * (2d * s - t);
        derivative[3] = 3d * t * t;
    }

    private Point3D[][]? FitPanel(double from, double to, BernsteinInterpolation along, BernsteinInterpolation across,
        Func<double, double, Point3D?> sample)
    {
        var sections = new Vector3D[along.Count][];
        for (var i = 0; i < along.Count; i++)
        {
            var u = from + (to - from) * along.Stations[i];
            var values = new Vector3D[across.Count];
            for (var j = 0; j < values.Length; j++)
            {
                if (sample(u, across.Stations[j]) is not { } point) return null;
                values[j] = point - _origin;
            }
            sections[i] = across.Controls(values);
        }

        var net = Enumerable.Range(0, along.Count).Select(_ => new Point3D[across.Count]).ToArray();
        for (var j = 0; j < across.Count; j++)
        {
            var rail = along.Controls(sections.Select(row => row[j]).ToArray());
            for (var i = 0; i < along.Count; i++)
            {
                var u = from + (to - from) * i / (along.Count - 1d);
                net[i][j] = (_origin + rail[i]) with { X = _origin.X + _width * u };
            }
        }
        return net;
    }

    private bool Qualified(Point3D[][] net, double from, double to, Func<double, double, Point3D?> sample)
    {
        // The control polygon proves that the X-station sections do not fold
        // in Y. The wall endpoint may have a vertical tangent.
        foreach (var row in net)
        {
            if (row[0].Y >= row[^1].Y || row.Any(point => !(point.Z - floor > 1e-7))) return false;
            for (var j = 1; j < row.Length; j++)
                if (row[j].Y < row[j - 1].Y) return false;
        }

        var uCount = 2 * net.Length + 1;
        var vCount = 2 * net[0].Length + 1;
        var uBasis = new double[net.Length];
        var vBasis = new double[net[0].Length];
        for (var i = 0; i <= uCount; i++)
        {
            var s = i / (double)uCount;
            BernsteinInterpolation.Basis(s, uBasis);
            for (var j = 0; j <= vCount; j++)
            {
                var t = j / (double)vCount;
                BernsteinInterpolation.Basis(t, vBasis);
                var fitted = new Vector3D(0d, 0d, 0d);
                for (var a = 0; a < net.Length; a++)
                for (var b = 0; b < net[a].Length; b++)
                    fitted += (net[a][b] - _origin) * (uBasis[a] * vBasis[b]);
                if (sample(from + (to - from) * s, t) is not { } expected
                    || !((fitted - (expected - _origin)).Length <= FitTolerance)) return false;
            }
        }
        return true;
    }

    private sealed class BernsteinInterpolation
    {
        private readonly double[][] _inverse;

        internal BernsteinInterpolation(int degree)
        {
            Count = degree + 1;
            Stations = Enumerable.Range(0, Count).Select(i => (1d - double.Cos(double.Pi * i / degree)) / 2d).ToArray();
            var system = new double[Count][];
            for (var i = 0; i < Count; i++)
            {
                system[i] = new double[2 * Count];
                Basis(Stations[i], system[i].AsSpan(0, Count));
                system[i][Count + i] = 1d;
            }
            for (var i = 0; i < Count; i++)
            {
                var pivot = i;
                for (var row = i + 1; row < Count; row++)
                    if (double.Abs(system[row][i]) > double.Abs(system[pivot][i])) pivot = row;
                (system[i], system[pivot]) = (system[pivot], system[i]);
                var divisor = system[i][i];
                for (var column = i; column < 2 * Count; column++) system[i][column] /= divisor;
                for (var row = 0; row < Count; row++)
                {
                    if (row == i) continue;
                    var factor = system[row][i];
                    for (var column = i; column < 2 * Count; column++) system[row][column] -= factor * system[i][column];
                }
            }
            _inverse = system.Select(row => row[Count..]).ToArray();
        }

        internal int Count { get; }
        internal double[] Stations { get; }

        internal Vector3D[] Controls(Vector3D[] values)
        {
            var controls = new Vector3D[Count];
            for (var i = 0; i < Count; i++)
            for (var j = 0; j < Count; j++)
                controls[i] += values[j] * _inverse[i][j];
            return controls;
        }

        internal static void Basis(double t, Span<double> values)
        {
            values.Clear();
            values[0] = 1d;
            for (var degree = 1; degree < values.Length; degree++)
            for (var i = degree; i >= 0; i--)
                values[i] = (1d - t) * values[i] + (i == 0 ? 0d : t * values[i - 1]);
        }
    }
}
