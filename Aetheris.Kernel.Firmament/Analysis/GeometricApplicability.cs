using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Analysis;

// Test the nominal support of a shop rule. A passing result says nothing
// about form error on a physical part. Separate trims can share one support.
internal static class GeometricApplicability
{
    private sealed record Support(bool Cylinder, Point3D Origin, Vector3D Direction, double Radius);

    private static Support? Resolve(BrepBody? body, IReadOnlyList<int> faces)
    {
        if (body == null) return null;
        Support? first = null;
        foreach (var face in faces)
        {
            if (!body.TryGetFaceSurface(new(face), out var surface)) return null;
            Support current;
            if (surface?.Plane is { } p) current = new(false, p.Origin, p.Normal.ToVector(), 0);
            else if (surface?.Cylinder is { } c) current = new(true, c.Origin, c.Axis.ToVector(), c.Radius);
            else return null;
            first ??= current;
            if (first.Cylinder != current.Cylinder || first.Direction.Cross(current.Direction).Length > 1e-10) return null;
            var delta = current.Origin - first.Origin;
            if (first.Cylinder ? delta.Cross(first.Direction).Length > 1e-9 || Math.Abs(current.Radius - first.Radius) > 1e-9
                : Math.Abs(delta.Dot(first.Direction)) > 1e-9) return null;
        }
        return first;
    }

    internal static string? Check(FirmamentStepExportResult export, GeometricRequirement rule,
        Step242SemanticPmiInspectionResult inspection)
    {
        var items = export.RuntimeStepPmi ?? [];
        var controls = items.OfType<Step242SemanticPmiGeometricTolerance>().Where(g => g.Name == rule.Name).ToArray();
        if (controls is not [var control] || Resolve(export.RuntimeBody, control.GeometricFaceIds) is not { } target)
            return "Select one planar support or one cylindrical shaft. Its finished faces must resolve to a single plane or cylinder.";
        if (rule.Kind == "Flatness" && target.Cylinder)
            return "Flatness needs a plane. Select a flat face or use Cylindricity on the shaft.";
        if (rule.Kind == "Cylindricity" && !target.Cylinder)
            return "Cylindricity needs a cylindrical shaft. Select a bore or use Flatness on the plane.";
        bool axis = target.Cylinder && rule.Kind != "Cylindricity";
        if (axis ? rule.ZoneForm != "Cylindrical" : rule.ZoneForm != null && (target.Cylinder || rule.ZoneForm != "BetweenSurfaces"))
            return axis ? "Use zone: Cylindrical for an axis orientation control." : "Remove the zone override for this surface control.";

        if (rule.DatumReferences is [var label])
        {
            var datums = items.OfType<Step242SemanticPmiDatum>().Where(d => d.Label == label).ToArray();
            if (datums is not [var datum] || Resolve(export.RuntimeBody, datum.GeometricFaceIds) is not { Cylinder: false } plane)
                return $"Datum {label} must resolve to one planar support. Select a planar datum face.";
            var parallel = target.Direction.Cross(plane.Direction).Length <= 1e-10;
            var orthogonal = Math.Abs(target.Direction.Dot(plane.Direction)) <= 1e-10;
            if (!axis && parallel && Math.Abs((plane.Origin - target.Origin).Dot(plane.Direction)) <= 1e-9)
                return $"The target coincides with datum {label}. Select a distinct reference plane.";
            // A shaft supplies an axis direction. A plane supplies a normal.
            var needsParallelDirections = axis ? rule.Kind == "Perpendicularity" : rule.Kind == "Parallelism";
            if (needsParallelDirections ? !parallel : !orthogonal)
                return $"The nominal {(axis ? "axis" : "face")} is not {(rule.Kind == "Parallelism" ? "parallel" : "perpendicular")} to datum {label}. Choose a compatible planar datum or change the control.";
        }
        var emitted = inspection.Items.Where(i => (i.AuthoredName ?? i.Name) == rule.Name).ToArray();
        if (emitted is not [var row] || row.Kind != rule.Kind || row.Value != rule.Tolerance ||
            !row.DatumReferences.SequenceEqual(rule.DatumReferences) || row.GeometricFaceEntityIds.Count == 0 ||
            (rule.ZoneForm != null && !row.ZoneForms.Contains(Step242GeometricToleranceKinds.ZoneForms[rule.ZoneForm])))
            return "STEP readback did not retain the control, its zone, datum order and face association.";
        return null;
    }
}
