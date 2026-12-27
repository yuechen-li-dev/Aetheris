using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>
/// A support that is narrow beside the cells holding it. The part should be able to tilt on it, as on the end of a rod,
/// but one large cell cannot tilt about a small patch inside it, so the support acts like a clamp and the part comes
/// out too stiff. A plate on four 2 mm feet came out more than twice too stiff on 22 mm cells.
/// </summary>
internal sealed record NarrowSupport(string Name, BoundingBox3D Footprint, double Width, double Length, double Cell)
{
    /// <summary>
    /// The largest cell that lets the part tilt, in support widths. On the same plate three grids with cells of 0.7 to 0.9
    /// widths agree to 0.1 %; at 1.4 widths one was 17 % too stiff.
    /// </summary>
    internal const double CellsPerWidth = 1;

    /// <summary>How often its cells must be halved.</summary>
    public int Levels => Math.Max(0, (int)Math.Ceiling(Math.Log2(Cell / (CellsPerWidth * Width)) - 1e-9));

    /// <summary>Roughly how many splits that takes: the cells along the support at every level, and those that grade the grid around them.</summary>
    public double Splits(int levels) => Enumerable.Range(1, levels).Sum(level => 4 * Math.Max(1, Length / Cell * (1 << level)));

    public static IReadOnlyList<NarrowSupport> Of(LinearElasticAnalysisIr analysis, IReadOnlyDictionary<string, MechanicsBoundaryQuadraturePlan?> plans, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active)
    {
        var narrow = new List<NarrowSupport>();
        Dictionary<CellIndex, (ContinuumCell Cell, MechanicsQuadraturePlan Plan)>? cells = null;
        foreach (var constraint in analysis.Constraints)
        {
            if (constraint.FoundationPascalPerMeter is not null || plans.GetValueOrDefault(constraint.Id) is not { Curved: false } plan) continue;
            Vector3D u = plan.Frame.TangentU, v = plan.Frame.TangentV;
            var points = plan.Fragments.SelectMany(f => f.Points).ToArray();
            double area = points.Sum(p => p.AreaWeight);
            if (!(area > 0)) continue;
            Vector3D At(Point3D p) => p - Point3D.Origin;
            double cu = points.Sum(p => At(p.Position).Dot(u) * p.AreaWeight) / area, cv = points.Sum(p => At(p.Position).Dot(v) * p.AreaWeight) / area;
            double uu = 0, vv = 0, uv = 0;
            foreach (var p in points)
            {
                double a = At(p.Position).Dot(u) - cu, b = At(p.Position).Dot(v) - cv;
                uu += a * a * p.AreaWeight / area; vv += b * b * p.AreaWeight / area; uv += a * b * p.AreaWeight / area;
            }
            // The rectangle with the same second moments: w²/12 across, l²/12 along.
            double mean = (uu + vv) / 2, spread = Math.Sqrt((uu - vv) * (uu - vv) / 4 + uv * uv);
            double width = Math.Sqrt(12 * Math.Max(0, mean - spread)), length = Math.Sqrt(12 * (mean + spread));
            if (!(width > 0)) continue;
            double angle = .5 * Math.Atan2(2 * uv, uu - vv) + Math.PI / 2;
            var across = u * Math.Cos(angle) + v * Math.Sin(angle);

            cells ??= active.ToDictionary(item => item.Cell.Index);
            double Size(BoundingBox3D box)
            {
                var size = box.Max - box.Min;
                return Math.Min(size.X / Math.Max(1e-12, Math.Abs(across.X)), Math.Min(size.Y / Math.Max(1e-12, Math.Abs(across.Y)), size.Z / Math.Max(1e-12, Math.Abs(across.Z))));
            }
            double cell = 0;
            foreach (var index in plan.Fragments.Select(f => f.Cell).Distinct())
            {
                if (!cells.TryGetValue(index, out var held)) continue;
                var size = Size(held.Cell.Bounds);
                if (size <= CellsPerWidth * width) continue;
                // A wall held over its whole end is clamped in truth, however thin it is.
                double min = double.MaxValue, max = double.MinValue;
                foreach (var point in held.Plan.MaterialPoints) { var s = At(point.Position).Dot(across); min = Math.Min(min, s); max = Math.Max(max, s); }
                if (max - min > 1.5 * width) cell = Math.Max(cell, size);
            }
            if (!(cell > 0)) continue;
            var corners = plan.Fragments.SelectMany(f => f.Polygon.Count > 0 ? f.Polygon : f.Points.Select(p => p.Position)).ToArray();
            var margin = new Vector3D(width, width, width) * .5;
            narrow.Add(new(constraint.Condition ?? constraint.Id, new(
                new Point3D(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Min(p => p.Z)) - margin,
                new Point3D(corners.Max(p => p.X), corners.Max(p => p.Y), corners.Max(p => p.Z)) + margin), width, length, cell));
        }
        return narrow;
    }
}
