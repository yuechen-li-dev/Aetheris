using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Geometry;

/// <summary>
/// Several solids of one material that are one physical piece. Space that two of them fill is filled once, and a surface
/// where they meet is not there. A face is found by the name of the part that has it.
/// </summary>
internal sealed class FusedRegion : IContinuumRegion, IBoundsClassificationCapability, IPlanarBoundaryDomainCapability, ICurvedBoundaryCapability, ISurfaceSidesCapability
{
    /// <summary>How far to either side of a shared surface the parts are asked, in metres. It must clear their boundary bands.</summary>
    private const double Beside = 4e-9;
    private readonly IReadOnlyList<(string Name, ImportedBrepAnalysisRegion Region)> parts;

    public FusedRegion(RegionId id, IReadOnlyList<(string Name, ImportedBrepAnalysisRegion Region)> parts)
    {
        this.parts = parts; Id = id;
        var boxes = parts.Select(p => p.Region.Bounds).ToArray();
        Bounds = new(new(boxes.Min(b => b.Min.X), boxes.Min(b => b.Min.Y), boxes.Min(b => b.Min.Z)), new(boxes.Max(b => b.Max.X), boxes.Max(b => b.Max.Y), boxes.Max(b => b.Max.Z)));
    }

    public RegionId Id { get; }
    public BoundingBox3D Bounds { get; }

    public ContinuumPointClassification Classify(Point3D point, double tolerance = 1e-9)
    {
        var on = 0;
        foreach (var (_, region) in parts)
        {
            if (Outside(region.Bounds, point, tolerance)) continue;
            var found = region.Classify(point, tolerance);
            if (found == ContinuumPointClassification.Inside) return found;
            if (found == ContinuumPointClassification.Boundary) on++;
        }
        if (on == 0) return ContinuumPointClassification.Outside;
        if (on == 1) return ContinuumPointClassification.Boundary;
        // On the surface of two parts at once: inside the piece when material lies all round.
        foreach (var x in new[] { -Beside, Beside }) foreach (var y in new[] { -Beside, Beside }) foreach (var z in new[] { -Beside, Beside })
            if (parts.All(p => p.Region.Classify(point + new Vector3D(x, y, z), tolerance) == ContinuumPointClassification.Outside)) return ContinuumPointClassification.Boundary;
        return ContinuumPointClassification.Inside;
    }

    private static bool Outside(BoundingBox3D b, Point3D p, double tolerance) => p.X < b.Min.X - tolerance || p.X > b.Max.X + tolerance
        || p.Y < b.Min.Y - tolerance || p.Y > b.Max.Y + tolerance || p.Z < b.Min.Z - tolerance || p.Z > b.Max.Z + tolerance;

    public ContinuumBoundsClassification ClassifyBounds(BoundingBox3D bounds, double tolerance = 1e-9)
    {
        var cut = false;
        foreach (var (_, region) in parts)
        {
            var found = region.ClassifyBounds(bounds, tolerance);
            if (found == ContinuumBoundsClassification.Inside) return found;
            cut |= found == ContinuumBoundsClassification.Cut;
        }
        return cut ? ContinuumBoundsClassification.Cut : ContinuumBoundsClassification.Outside;
    }

    public IReadOnlyList<SurfaceSide>? SidesNear(BoundingBox3D box) => parts.SelectMany(part => part.Region.SidesNear(box)!).ToArray();

    private ImportedBrepAnalysisRegion? Owner(string path) => parts.Where(p => path.StartsWith(p.Name + ".", StringComparison.Ordinal)).Select(p => p.Region).FirstOrDefault();

    public bool TryResolvePlanarBoundary(string semanticPath, string? exactBrepFaceId, out PlanarBoundaryDomain domain)
    {
        domain = null!;
        return Owner(semanticPath)?.TryResolvePlanarBoundary(semanticPath, exactBrepFaceId, out domain) == true;
    }

    public bool TryResolveCurvedBoundary(string semanticPath, string? exactBrepFaceId, out CurvedBoundaryDomain domain)
    {
        domain = null!;
        return Owner(semanticPath)?.TryResolveCurvedBoundary(semanticPath, exactBrepFaceId, out domain) == true;
    }

    /// <summary>The other part that covers some of a face, if one does. Such a face is not all on the outside of the piece.</summary>
    public string? CoveredBy(string path, string faceId)
    {
        var owner = Owner(path)!; var samples = new List<(Point3D Point, Vector3D Normal)>();
        if (owner.TryResolvePlanarBoundary(path, faceId, out var flat))
        {
            double u0 = flat.OuterLoop.Min(p => p.U), u1 = flat.OuterLoop.Max(p => p.U), v0 = flat.OuterLoop.Min(p => p.V), v1 = flat.OuterLoop.Max(p => p.V);
            var inward = flat.TryOrientFromMaterialSide(owner, out var oriented) && oriented.OutwardNormal.Dot(flat.OutwardNormal) < 0 ? -1 : 1;
            for (var i = 0; i < 24; i++) for (var j = 0; j < 24; j++)
                samples.Add((flat.Evaluate(u0 + (u1 - u0) * (i + .5) / 24, v0 + (v1 - v0) * (j + .5) / 24), flat.OutwardNormal * inward));
        }
        else if (owner.TryResolveCurvedBoundary(path, faceId, out var round)) samples.AddRange(round.Sample(_ => double.PositiveInfinity).Select(s => (s.Point, s.Normal)));
        foreach (var (point, normal) in samples)
            if (owner.Classify(point) == ContinuumPointClassification.Boundary && parts.FirstOrDefault(p => p.Region != owner && p.Region.Classify(point + normal * (100 * Beside)) != ContinuumPointClassification.Outside) is { Name: { } name }) return name;
        return null;
    }
}
