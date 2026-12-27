using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Geometry;

/// <summary>A region that can lay out a curved face for integration.</summary>
public interface ICurvedBoundaryCapability
{
    bool TryResolveCurvedBoundary(string semanticPath, string? exactBrepFaceId, out CurvedBoundaryDomain domain);
}

/// <summary>A rectangle of a face's parameters.</summary>
public readonly record struct ParameterPatch(double U0, double U1, double V0, double V1);

/// <summary>
/// A curved face as parameter rectangles on its exact surface. A rectangle can reach past the face where its trim is not
/// along the parameters; <see cref="Normal"/> is null there.
/// </summary>
public sealed class CurvedBoundaryDomain(string faceId, Func<double, double, Point3D> point, Func<double, double, Vector3D?> normal, IReadOnlyList<ParameterPatch> patches)
{
    private static readonly (double At, double Weight)[] Gauss = [(-Math.Sqrt(.6), 5d / 9), (0, 8d / 9), (Math.Sqrt(.6), 5d / 9)];
    private double? area;

    public string FaceId { get; } = faceId;
    public IReadOnlyList<ParameterPatch> Patches { get; } = patches;
    public Point3D Point(double u, double v) => point(u, v);

    /// <summary>The outward unit normal, or null off the face.</summary>
    public Vector3D? Normal(double u, double v) => normal(u, v);

    public double Area => area ??= Sample(_ => double.PositiveInfinity).Sum(s => s.Weight);

    /// <summary>
    /// Points, outward normals and area weights. Each patch is halved until its sides are at most half of
    /// <paramref name="cell"/> at its centre, and eight times further where the trim crosses it.
    /// </summary>
    public IEnumerable<(Point3D Point, Vector3D Normal, double Weight)> Sample(Func<Point3D, double> cell)
    {
        var open = new Stack<(ParameterPatch Patch, int Trim)>(Patches.Reverse().Select(p => (p, 0)));
        while (open.Count > 0)
        {
            var (p, trim) = open.Pop();
            double du = p.U1 - p.U0, dv = p.V1 - p.V0, um = (p.U0 + p.U1) / 2, vm = (p.V0 + p.V1) / 2;
            // The longest of three chords: a sphere's parallel is short near its pole only.
            double across = new[] { p.V0, vm, p.V1 }.Max(v => Chord(p.U0, v, p.U1, v)), along = Chord(um, p.V0, um, p.V1), limit = cell(point(um, vm)) / 2;
            bool wide = across > limit || du > Math.PI / 4, tall = along > limit || dv > Math.PI / 4 && along > across;
            if (wide || tall) { Split(wide, tall, trim); continue; }
            var samples = new List<(Point3D, Vector3D, double)>(9);
            foreach (var (a, wa) in Gauss)
                foreach (var (b, wb) in Gauss)
                {
                    double u = um + a * du / 2, v = vm + b * dv / 2;
                    if (normal(u, v) is { } n) samples.Add((point(u, v), n, wa * wb * du * dv / 4 * Stretch(u, v, du, dv)));
                }
            if (samples.Count is > 0 and < 9 && trim < 3) { Split(true, true, trim + 1); continue; }
            foreach (var sample in samples) yield return sample;

            void Split(bool u, bool v, int level)
            {
                foreach (var (v0, v1) in v ? [(vm, p.V1), (p.V0, vm)] : new[] { (p.V0, p.V1) })
                    foreach (var (u0, u1) in u ? [(um, p.U1), (p.U0, um)] : new[] { (p.U0, p.U1) })
                        open.Push((new(u0, u1, v0, v1), level));
            }
        }
        double Chord(double u0, double v0, double u1, double v1) => (point(u1, v1) - point(u0, v0)).Length;
    }

    private double Stretch(double u, double v, double du, double dv)
    {
        double hu = du * 1e-4, hv = dv * 1e-4;
        return ((point(u + hu, v) - point(u - hu, v)) / (2 * hu)).Cross((point(u, v + hv) - point(u, v - hv)) / (2 * hv)).Length;
    }
}
