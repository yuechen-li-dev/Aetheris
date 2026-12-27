using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>
/// The material close to rigid restraints. Where a rigidly held face meets a free one the elastic stress has no finite
/// value, so a peak there measures the grid and not the part. A face held only along its own normal, as at a symmetry
/// plane, has no such edge, nor does an elastic foundation.
/// </summary>
internal sealed class SupportZone
{
    private readonly (Point3D Min, Point3D Max)[] boxes;
    private readonly double clearance;
    private SupportZone((Point3D, Point3D)[] boxes, double clearance) { this.boxes = boxes; this.clearance = clearance * (1 - 1e-6); }

    public bool IsEmpty => boxes.Length == 0;

    public static SupportZone Of(LinearElasticAnalysisIr analysis, IReadOnlyDictionary<string, MechanicsBoundaryQuadraturePlan?> plans, double clearance, IReadOnlyList<(Point3D Min, Point3D Max)>? contacts = null)
    {
        if (!(clearance > 0)) return new([], 0);
        // Where a contact ends, two bodies meet in a corner, and the stress has no finite value there either.
        var boxes = new List<(Point3D, Point3D)>(contacts ?? []);
        foreach (var constraint in analysis.Constraints)
        {
            if (constraint.FoundationPascalPerMeter is not null || plans.GetValueOrDefault(constraint.Id) is not { } plan) continue;
            var n = plan.Frame.Normal;
            if (!plan.Curved && constraint.Components.Count == 1 && Math.Abs(constraint.Components.Single() switch { DisplacementComponent.X => n.X, DisplacementComponent.Y => n.Y, _ => n.Z }) > 1 - 1e-9) continue;
            foreach (var fragment in plan.Fragments)
            {
                var points = fragment.Polygon.Count > 0 ? fragment.Polygon : fragment.Points.Select(p => p.Position).ToArray();
                boxes.Add((new(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)), new(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z))));
            }
        }
        return new(boxes.ToArray(), clearance);
    }

    public bool Holds(Point3D point) => Reaches(new(point, point));

    public bool Reaches(BoundingBox3D box)
    {
        foreach (var (min, max) in boxes)
        {
            double x = Gap(box.Min.X, box.Max.X, min.X, max.X), y = Gap(box.Min.Y, box.Max.Y, min.Y, max.Y), z = Gap(box.Min.Z, box.Max.Z, min.Z, max.Z);
            if (x * x + y * y + z * z < clearance * clearance) return true;
        }
        return false;
        static double Gap(double a0, double a1, double b0, double b1) => Math.Max(0, Math.Max(b0 - a1, a0 - b1));
    }
}
