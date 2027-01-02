using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Drawing;

namespace Aetheris.PlasticShell;

/// <summary>A shaded picture of bodies with their edges, looked at along one direction without perspective, and where each
/// point of the model lands in it. Small, and the same on every machine.</summary>
internal sealed class PartPicture
{
    internal readonly record struct Color(byte R, byte G, byte B)
    {
        internal static Color Of(string hex) => new(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    /// <summary>A body made ready to draw: its mesh, its visible edges, and the way out of it.</summary>
    internal sealed class Solid
    {
        internal IReadOnlyList<DisplayFaceMeshPatch> Patches { get; }
        internal IReadOnlyList<(int Edge, IReadOnlyList<Point3D> Points, bool Sharp)> Edges { get; }
        internal double Outward { get; }
        internal Solid(BrepBody body)
        {
            var size = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? p : Point3D.Origin).ToArray();
            var diagonal = new Vector3D(size.Max(p => p.X) - size.Min(p => p.X), size.Max(p => p.Y) - size.Min(p => p.Y), size.Max(p => p.Z) - size.Min(p => p.Z)).Length;
            var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.Default with { ChordTolerance = double.Max(diagonal / 3000, 1e-4), AngularToleranceRadians = double.Pi / 36, MaximumSegments = 256 }).Value;
            Patches = mesh.FacePatches.Where(p => p.TriangleIndices.Count > 0).ToArray();
            var volume = 0d;
            foreach (var patch in Patches)
                for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
                {
                    var (a, b, c) = (patch.Positions[patch.TriangleIndices[i]], patch.Positions[patch.TriangleIndices[i + 1]], patch.Positions[patch.TriangleIndices[i + 2]]);
                    var cross = (b - a).Cross(c - a); var n = patch.Normals[patch.TriangleIndices[i]] + patch.Normals[patch.TriangleIndices[i + 1]] + patch.Normals[patch.TriangleIndices[i + 2]];
                    volume += (cross.Dot(n) < 0 ? -1 : 1) * (a - Point3D.Origin).Dot((b - Point3D.Origin).Cross(c - Point3D.Origin));
                }
            Outward = volume < 0 ? -1 : 1;
            var faceOf = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (l, f.Id))).ToDictionary(x => x.l, x => x.Id);
            var beside = body.Topology.Coedges.GroupBy(c => c.EdgeId).ToDictionary(g => g.Key, g => g.Select(c => faceOf[c.LoopId]).Distinct().ToArray());
            var patchOf = Patches.ToDictionary(p => p.FaceId);
            Vector3D Normal(FaceId face, Point3D at)
            {
                if (!patchOf.TryGetValue(face, out var patch)) return Vector3D.Zero;
                var (nearest, best) = (0, double.PositiveInfinity);
                for (var i = 0; i < patch.Positions.Count; i++) { var d = patch.Positions[i] - at; var square = d.Dot(d); if (square < best) (nearest, best) = (i, square); }
                var n = patch.Normals[nearest];
                return n.Length > 0 ? n / n.Length : n;
            }
            Edges = mesh.EdgePolylines.Where(e => e.Points.Count > 1).Select(e => (e.EdgeId.Value, e.Points,
                !beside.TryGetValue(e.EdgeId, out var faces) || faces.Length == 2 && Normal(faces[0], e.Points[e.Points.Count / 2]).Dot(Normal(faces[1], e.Points[e.Points.Count / 2])) < 0.94)).ToArray();
        }
    }

    /// <summary>A body in the picture: the color of each of its faces, and where it is moved to.</summary>
    internal sealed record Item(Solid Solid, Func<int, Color> Paint, Vector3D Offset = default, IReadOnlySet<int>? RedEdges = null);

    internal byte[] Png { get; }
    private readonly Vector3D right, up, toward; private readonly double scale, u0, v0; private readonly int width, height; private readonly float[] depth;
    private const int Over = 2;

    /// <param name="toward">From the model to the eye.</param>
    /// <param name="centre">The middle of the picture, or null to frame everything.</param>
    /// <param name="span">How much of the model, in millimetres, the picture's height shows, or 0 to frame everything.</param>
    /// <param name="cut">What lies on the normal's side of this plane is taken away, and the material it goes through is filled.</param>
    internal PartPicture(IReadOnlyList<Item> items, Vector3D toward, Vector3D up, int width, int height, Point3D? centre = null, double span = 0, (Point3D At, Vector3D Normal)? cut = null)
    {
        (this.width, this.height) = (width * Over, height * Over);
        this.toward = toward / toward.Length;
        right = up.Cross(this.toward); right /= right.Length;
        this.up = this.toward.Cross(right);
        (double U, double V, double D) At(Point3D p) { var q = p - Point3D.Origin; return (q.Dot(right), q.Dot(this.up), q.Dot(this.toward)); }
        bool Gone(Point3D p) => cut is { } c && (p - c.At).Dot(c.Normal) > 1e-9;
        var seen = items.SelectMany(i => i.Solid.Patches.SelectMany(p => p.Positions.Select(x => x + i.Offset))).Where(p => !Gone(p)).Select(At).ToArray();
        var (minU, maxU, minV, maxV) = (seen.Min(s => s.U), seen.Max(s => s.U), seen.Min(s => s.V), seen.Max(s => s.V));
        var middle = centre is { } at ? At(at) : ((minU + maxU) / 2, (minV + maxV) / 2, 0);
        scale = span > 0 ? this.height / span : double.Min(this.width / (1.06 * (maxU - minU)), this.height / (1.06 * (maxV - minV)));
        (u0, v0) = (middle.Item1 - this.width / 2d / scale, middle.Item2 + this.height / 2d / scale);
        var rgb = new byte[3 * this.width * this.height]; Array.Fill(rgb, (byte)255);
        depth = new float[this.width * this.height]; Array.Fill(depth, float.NegativeInfinity);
        // A cut through material shows as the inside of its far wall. Those pixels are the cut face itself.
        var inside = new bool[this.width * this.height];
        var light = this.toward * 0.8 + this.up * 0.5 - right * 0.35; light /= light.Length;
        foreach (var item in items)
            foreach (var patch in item.Solid.Patches)
            {
                var color = item.Paint(patch.FaceId.Value);
                var points = patch.Positions.Select(p => p + item.Offset).ToArray();
                var screen = points.Select(p => { var (u, v, d) = At(p); return ((u - u0) * scale, (v0 - v) * scale, d); }).ToArray();
                for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
                {
                    int ia = patch.TriangleIndices[i], ib = patch.TriangleIndices[i + 1], ic = patch.TriangleIndices[i + 2];
                    var (a, b, c) = (screen[ia], screen[ib], screen[ic]);
                    var area = (b.Item1 - a.Item1) * (c.Item2 - a.Item2) - (b.Item2 - a.Item2) * (c.Item1 - a.Item1);
                    if (double.Abs(area) < 1e-9) continue;
                    var (x0, x1) = (int.Max(0, (int)double.Ceiling(double.Min(a.Item1, double.Min(b.Item1, c.Item1)) - .5)), int.Min(this.width - 1, (int)double.Floor(double.Max(a.Item1, double.Max(b.Item1, c.Item1)) - .5)));
                    var (y0, y1) = (int.Max(0, (int)double.Ceiling(double.Min(a.Item2, double.Min(b.Item2, c.Item2)) - .5)), int.Min(this.height - 1, (int)double.Floor(double.Max(a.Item2, double.Max(b.Item2, c.Item2)) - .5)));
                    for (var y = y0; y <= y1; y++)
                        for (var x = x0; x <= x1; x++)
                        {
                            var (px, py) = (x + .5, y + .5);
                            var wb = ((px - a.Item1) * (c.Item2 - a.Item2) - (py - a.Item2) * (c.Item1 - a.Item1)) / area;
                            var wc = ((b.Item1 - a.Item1) * (py - a.Item2) - (b.Item2 - a.Item2) * (px - a.Item1)) / area;
                            var wa = 1 - wb - wc;
                            if (wa < -1e-9 || wb < -1e-9 || wc < -1e-9) continue;
                            var d = wa * a.d + wb * b.d + wc * c.d; var k = y * this.width + x;
                            if (d <= depth[k]) continue;
                            if (cut is not null && Gone(Point3D.Origin + (points[ia] - Point3D.Origin) * wa + (points[ib] - Point3D.Origin) * wb + (points[ic] - Point3D.Origin) * wc)) continue;
                            var n = (patch.Normals[ia] * wa + patch.Normals[ib] * wb + patch.Normals[ic] * wc) * item.Solid.Outward;
                            n = n.Length > 0 ? n / n.Length : this.toward;
                            depth[k] = (float)d; inside[k] = cut is not null && n.Dot(this.toward) < 0;
                            var shade = 0.58 + 0.42 * double.Max(0, double.Abs(n.Dot(light)));
                            if (inside[k]) { shade = (x + y) / (5 * Over) % 2 == 0 ? 0.62 : 0.78; }
                            (rgb[3 * k], rgb[3 * k + 1], rgb[3 * k + 2]) = ((byte)(color.R * shade), (byte)(color.G * shade), (byte)(color.B * shade));
                        }
                }
            }
        var bias = 2.5 / scale;
        foreach (var item in items)
            foreach (var (edge, line, sharp) in item.Solid.Edges)
            {
                var red = item.RedEdges?.Contains(edge) == true;
                if (!red && !sharp) continue;
                var (half, color) = red ? (2.6 * Over, new Color(220, 0, 0)) : (0.55 * Over, new Color(30, 32, 36));
                for (var i = 1; i < line.Count; i++)
                {
                    var (p, q) = (line[i - 1] + item.Offset, line[i] + item.Offset); var (a, b) = (At(p), At(q));
                    var steps = int.Max(1, (int)(double.Hypot(a.U - b.U, a.V - b.V) * scale));
                    for (var s = 0; s <= steps; s++)
                    {
                        var t = (double)s / steps;
                        if (Gone(p + (q - p) * t)) continue;
                        var (x, y, d) = (((a.U + (b.U - a.U) * t) - u0) * scale, (v0 - (a.V + (b.V - a.V) * t)) * scale, a.D + (b.D - a.D) * t);
                        for (var yy = (int)(y - half); yy <= y + half; yy++)
                            for (var xx = (int)(x - half); xx <= x + half; xx++)
                            {
                                if (xx < 0 || yy < 0 || xx >= this.width || yy >= this.height || double.Hypot(xx + .5 - x, yy + .5 - y) > half + .3) continue;
                                var k = yy * this.width + xx;
                                if (d + bias * (red ? 3 : 1) < depth[k] || inside[k] && !red) continue;
                                (rgb[3 * k], rgb[3 * k + 1], rgb[3 * k + 2]) = (color.R, color.G, color.B);
                            }
                    }
                }
            }
        var final = new byte[3 * width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                for (var c = 0; c < 3; c++)
                {
                    var sum = 0;
                    for (var j = 0; j < Over; j++) for (var i = 0; i < Over; i++) sum += rgb[3 * ((y * Over + j) * this.width + x * Over + i) + c];
                    final[3 * (y * width + x) + c] = (byte)(sum / (Over * Over));
                }
        Png = DeckPng.Write(width, height, final);
    }

    /// <summary>Where a point of the model is in the picture, as fractions of its width and height from the top left.</summary>
    internal (double X, double Y) Find(Point3D p)
    {
        var q = p - Point3D.Origin;
        return ((q.Dot(right) - u0) * scale / width, (v0 - q.Dot(up)) * scale / height);
    }
    /// <summary>A millimetre of the model, as a fraction of the picture's height.</summary>
    internal double Millimetre => scale / height;
    /// <summary>Whether nothing stands in front of a point.</summary>
    internal bool Sees(Point3D p)
    {
        var (fx, fy) = Find(p); var (x, y) = ((int)(fx * width), (int)(fy * height));
        return x >= 0 && y >= 0 && x < width && y < height && (p - Point3D.Origin).Dot(toward) >= depth[y * width + x] - 8 / scale;
    }
}
