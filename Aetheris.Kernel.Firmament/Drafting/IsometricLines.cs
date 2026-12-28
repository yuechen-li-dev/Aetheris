using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Visualization;

namespace Aetheris.Kernel.Firmament.Drafting;

/// <summary>An isometric line drawing of the finished solid with its hidden lines removed, in mm, so that it can lie beside the plan view
/// it came from. It is a picture for people; nothing is measured from it.</summary>
public static class IsometricLines
{
    private static readonly Vector3D Eye = Unit(1, -1, 1), Right = Unit(1, 1, 0), Up = Unit(-1, 1, 2);
    private static Vector3D Unit(double x, double y, double z) { var l = Math.Sqrt(x * x + y * y + z * z); return new(x / l, y / l, z / l); }
    private static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static double Dot(Point3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Point3D Mix(Point3D a, Point3D b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

    private readonly record struct Flat(double U, double V, double W);
    private static Flat See(Point3D p) => new(Dot(p, Right), Dot(p, Up), Dot(p, Eye));

    public static IReadOnlyList<IReadOnlyList<P2>> Of(BrepBody body)
    {
        var meshed = BrepDisplayTessellator.Tessellate(body, new(Math.PI / 24, 0.05, 8, 64) { Presentation = true });
        if (!meshed.IsSuccess) return [];
        var patches = meshed.Value.FacePatches; var solid = new Screen(patches);
        var lines = new List<IReadOnlyList<P2>>();

        var sides = body.Topology.Faces.SelectMany(f => f.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds)
            .Select(c => (Edge: body.Topology.GetCoedge(c).EdgeId.Value, Face: f.Id.Value))).Distinct().ToLookup(s => s.Edge, s => s.Face);
        var byFace = patches.ToLookup(p => p.FaceId.Value);
        foreach (var edge in BrepWireframeSvgRenderer.SampleGeometry(body, new(Density: 2)).Boundaries)
            if (!Smooth([.. sides[edge.EdgeId!.Value].Select(f => byFace[f].FirstOrDefault())], edge)) lines.AddRange(Visible(edge.Points, solid));

        // Where a round face turns away from the eye.
        foreach (var patch in patches)
            for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
            {
                var cut = new List<Point3D>(2);
                for (var k = 0; k < 3 && cut.Count < 2; k++)
                {
                    var (a, b) = (patch.TriangleIndices[i + k], patch.TriangleIndices[i + (k + 1) % 3]);
                    var (fa, fb) = (Dot(patch.Normals[a], Eye), Dot(patch.Normals[b], Eye));
                    if (fa > 0 != fb > 0) cut.Add(Mix(patch.Positions[a], patch.Positions[b], fa / (fa - fb)));
                }
                if (cut.Count == 2) lines.AddRange(Visible(cut, solid));
            }
        return lines;
    }

    /// <summary>A seam, or a line where a round runs into a flat face: nothing to see there.</summary>
    private static bool Smooth(DisplayFaceMeshPatch?[] faces, BrepWireframePolyline edge)
    {
        if (faces.Length == 1) return true;
        if (faces is not [{ } one, { } two]) return false;
        var middle = edge.Points.Count == 2 ? Mix(edge.Points[0], edge.Points[1], 0.5) : edge.Points[edge.Points.Count / 2];
        Vector3D Normal(DisplayFaceMeshPatch face)
        {
            var (best, normal) = (double.MaxValue, default(Vector3D));
            for (var i = 0; i < face.Positions.Count; i++)
            {
                var q = face.Positions[i]; var (x, y, z) = (q.X - middle.X, q.Y - middle.Y, q.Z - middle.Z); var along = Along(edge, x, y, z);
                if (x * x + y * y + z * z - along * along is var off && off < best) (best, normal) = (off, face.Normals[i]);
            }
            return normal;
        }
        return Dot(Normal(one), Normal(two)) > 0.995;
    }
    /// <summary>For a straight edge, distance is measured from the whole line, since a mesh may only have corners at its ends.</summary>
    private static double Along(BrepWireframePolyline edge, double x, double y, double z)
    {
        var (a, b) = (edge.Points[0], edge.Points[^1]); var (dx, dy, dz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z); var l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (l < 1e-9) return 0;
        var m = edge.Points[edge.Points.Count / 2]; var half = Mix(a, b, 0.5);
        var straight = Math.Abs(m.X - a.X) + Math.Abs(m.Y - a.Y) < 1e-9 || Math.Abs(half.X - m.X) + Math.Abs(half.Y - m.Y) + Math.Abs(half.Z - m.Z) < 1e-6 * l || edge.Points.Count == 2;
        return straight ? (x * dx + y * dy + z * dz) / l : 0;
    }

    private static IEnumerable<IReadOnlyList<P2>> Visible(IReadOnlyList<Point3D> points, Screen solid)
    {
        var run = new List<P2>();
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var (a, b) = (points[i], points[i + 1]); var (dx, dy, dz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            var steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy + dz * dz) / solid.Step), 1, 200);
            for (var k = 0; k < steps; k++)
            {
                var (from, to) = (Mix(a, b, (double)k / steps), Mix(a, b, (k + 1d) / steps));
                if (solid.Hides(See(Mix(from, to, 0.5)))) { if (run.Count > 1) yield return run; run = []; continue; }
                var (p, q) = (See(from), See(to));
                if (run.Count == 0) run.Add(new(p.U, p.V));
                // Keep a straight run as one piece.
                if (k > 0 && run.Count > 1) run[^1] = new(q.U, q.V); else run.Add(new(q.U, q.V));
            }
        }
        if (run.Count > 1) yield return run;
    }

    /// <summary>The solid's triangles as the eye sees them, binned so that a point only meets the few in front of it.</summary>
    private sealed class Screen
    {
        private const int Bins = 48;
        private readonly List<(Flat A, Flat B, Flat C)>[] _bins = new List<(Flat, Flat, Flat)>[Bins * Bins];
        private readonly double _u0, _v0, _cell, _slack;
        public double Step { get; }
        public Screen(IReadOnlyList<DisplayFaceMeshPatch> patches)
        {
            var all = patches.SelectMany(p => p.Positions).Select(See).ToArray();
            _u0 = all.Min(p => p.U); _v0 = all.Min(p => p.V);
            var size = Math.Max(all.Max(p => p.U) - _u0, all.Max(p => p.V) - _v0); _cell = size / Bins * 1.0001; _slack = size * 2e-3; Step = size / 150;
            foreach (var p in patches)
                for (var i = 0; i + 2 < p.TriangleIndices.Count; i += 3)
                {
                    var (a, b, c) = (See(p.Positions[p.TriangleIndices[i]]), See(p.Positions[p.TriangleIndices[i + 1]]), See(p.Positions[p.TriangleIndices[i + 2]]));
                    if (Math.Abs(Cross(a, b, c.U, c.V)) < 1e-9) continue;
                    var (x0, x1) = (Bin(Math.Min(a.U, Math.Min(b.U, c.U)), _u0), Bin(Math.Max(a.U, Math.Max(b.U, c.U)), _u0));
                    var (y0, y1) = (Bin(Math.Min(a.V, Math.Min(b.V, c.V)), _v0), Bin(Math.Max(a.V, Math.Max(b.V, c.V)), _v0));
                    for (var x = x0; x <= x1; x++) for (var y = y0; y <= y1; y++) (_bins[y * Bins + x] ??= []).Add((a, b, c));
                }
        }
        private int Bin(double at, double from) => Math.Clamp((int)((at - from) / _cell), 0, Bins - 1);
        private static double Cross(Flat a, Flat b, double u, double v) => (b.U - a.U) * (v - a.V) - (b.V - a.V) * (u - a.U);
        public bool Hides(Flat p)
        {
            foreach (var (a, b, c) in _bins[Bin(p.V, _v0) * Bins + Bin(p.U, _u0)] ?? [])
            {
                var (wc, wa, wb) = (Cross(a, b, p.U, p.V), Cross(b, c, p.U, p.V), Cross(c, a, p.U, p.V));
                if (!(wa >= 0 && wb >= 0 && wc >= 0 || wa <= 0 && wb <= 0 && wc <= 0)) continue;
                var sum = wa + wb + wc; if ((wa * a.W + wb * b.W + wc * c.W) / sum > p.W + _slack) return true;
            }
            return false;
        }
    }
}
