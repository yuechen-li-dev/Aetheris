#:project ../../Aetheris.Kernel.Core/Aetheris.Kernel.Core.csproj
#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
using System.Text.Json;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;

// Experimental support recovery for rational 1x2 flank patches. No STEP edits,
// thread designation or claims about trimmed length, starts or fit.
if (args.Length != 1) throw new ArgumentException("step-thread.cs <assembly.step>");
// Inspect the vendor's actual net before the default polynomial reduction.
using var original = Step242Importer.PreserveRationalSurfaces();
var index = Step242AssemblyImporter.OpenInspection(File.ReadAllText(args[0])).Value;
foreach (var part in index.Parts.Where(p => p.Root.HasValue))
{
    var packet = index.Packet(part.Id);
    if (!packet.Entities.Contains("RATIONAL_B_SPLINE_SURFACE", StringComparison.Ordinal)) continue;
    var result = packet.Materialize();
    if (!result.IsSuccess) { Console.Error.WriteLine($"Unavailable: {part.Id}"); continue; }
    var body = result.Value;
    foreach (var face in body.Topology.Faces)
    {
        if (!body.TryGetFaceSurfaceGeometry(face.Id, out var s) ||
            s?.BSplineSurfaceWithKnots is not { DegreeU: 1, DegreeV: 2, Weights: not null } spline ||
            Recover(spline) is not { } flank) continue;
        // Negative control: same endpoints and outline but one displaced interior pole.
        var net = spline.ControlPoints.Select(row => row.ToArray()).ToArray();
        net[1][net[1].Length / 2] += flank.Axis * 0.001;
        if (Recover(new(1, 2, net, spline.SurfaceForm, false, false, false, spline.KnotMultiplicitiesU,
                spline.KnotMultiplicitiesV, spline.KnotValuesU, spline.KnotValuesV, spline.KnotSpec, spline.Weights)) != null)
            throw new InvalidOperationException("An altered control net passed recovery.");
        Console.WriteLine(JsonSerializer.Serialize(new { part.Root, part.Name, face = face.Id.Value, flank }));
    }
}

static Flank? Recover(BSplineSurfaceWithKnots s)
{
    const double epsilon = 1e-8; // mm, intentionally much tighter than the import allowance
    var spans = s.KnotValuesV.Count - 1;
    if (s.UClosed || s.VClosed || s.SelfIntersect || s.Weights is not { } weights
        || s.ControlPoints.Count != 2 || s.KnotValuesU.Count != 2 || s.KnotMultiplicitiesU.Any(m => m != 2)
        || s.ControlPoints.Any(row => row.Count != 2 * spans + 1)
        || s.KnotMultiplicitiesV.Where((m,i) => m != (i == 0 || i == spans ? 3 : 2)).Any()) return null;

    var p = s.ControlPoints[0];
    var q = s.ControlPoints[1];
    for (var sectors = 3; sectors <= Math.Min(36, spans / 2); sectors++)
    {
        // Each turn advances by a translation. Project the mean of the arc
        // endpoints onto the plane of the first radial to locate the axis.
        var delta = p[sectors * 2] - p[0];
        if (!delta.TryNormalize(out var axis)) continue;
        var offset = Vector3D.Zero;
        for (var i = 0; i < sectors; i++) offset += (p[i * 2] - p[0]) / sectors;
        offset -= axis * offset.Dot(axis);
        var center = p[0] + offset;
        if (!(-offset).TryNormalize(out var radial)) continue;
        var tangent = axis.Cross(radial);
        var sense = Math.Sign(tangent.Dot(p[2] - center));
        if (sense == 0) continue;
        var theta = sense * 2 * double.Pi / sectors;
        var weight = double.Cos(theta / 2);
        var r0 = offset.Length;
        var r1 = (q[0] - center).Dot(radial);
        var dz = (q[0] - center).Dot(axis);
        if (r1 <= 0 || double.Abs(r1 - r0) < epsilon || double.Abs(dz) < epsilon) continue;

        // Reconstruct every pole and weight from the compact law, including
        // intermediate tangent controls. Preserve the original knot boundaries.
        var maxError = 0d;
        for (var j = 0; j < p.Count && maxError <= epsilon; j++)
        {
            var w = j % 2 == 0 ? 1 : weight;
            var angle = theta * j / 2;
            var ray = (radial * double.Cos(angle) + tangent * double.Sin(angle)) / w;
            var at = center + delta * (j / (2d * sectors));
            maxError = double.Max(maxError, (at + ray * r0 - p[j]).Length);
            maxError = double.Max(maxError, (at + ray * r1 + axis * dz - q[j]).Length);
            if (double.Abs(weights[0][j] - w) > 1e-13 || double.Abs(weights[1][j] - w) > 1e-13)
                maxError = double.PositiveInfinity;
        }
        if (!(maxError <= epsilon)) continue;

        // Independent evaluation against the imported NURBS. The planar projection
        // is circular, but rational interpolation of height is not linear in angle.
        var model = new Flank(center, axis, radial, r0, r1, dz, sense * delta.Length, sectors, (double)spans / sectors);
        double maxSample = 0, idealGap = 0;
        for (var j = 0; j < spans; j++)
        for (var iu = 0; iu <= 2; iu++)
        for (var iv = 0; iv <= 32; iv++)
        {
            var u = iu / 2d;
            var t = iv / 32d;
            var predicted = model.Evaluate(u, j, t, out var gap);
            var actual = s.Evaluate(s.DomainStartU + u * (s.DomainEndU - s.DomainStartU),
                s.KnotValuesV[j] + t * (s.KnotValuesV[j + 1] - s.KnotValuesV[j]));
            maxSample = double.Max(maxSample, (predicted - actual).Length);
            idealGap = double.Max(idealGap, gap);
        }
        if (!(maxSample <= epsilon)) return null;
        return model with { MaxPoleError = maxError, MaxSampleError = maxSample, IdealAxialGap = idealGap };
    }
    return null;
}

record Flank(Point3D Center, Vector3D Axis, Vector3D Radial, double Radius0, double Radius1, double AxialOffset,
    double SignedLead, int Sectors, double SupportTurns)
{
    public double MaxPoleError { get; init; }
    public double MaxSampleError { get; init; }
    public double IdealAxialGap { get; init; }

    // u runs across the flank. t is the local fraction of the original V knot interval.
    public Point3D Evaluate(double u, int span, double t, out double idealAxialGap)
    {
        var theta = Math.Sign(SignedLead) * 2 * double.Pi / Sectors;
        var a = (1 - t) * (1 - t);
        var b = 2 * t * (1 - t) * double.Cos(theta / 2);
        var c = t * t;
        var x = a + b + c * double.Cos(theta);
        var y = b * double.Tan(theta / 2) + c * double.Sin(theta);
        var arc = double.Atan2(y, x);
        var height = (b / 2 + c) / (a + b + c);
        var step = double.Abs(SignedLead) / Sectors;
        idealAxialGap = double.Abs(height - arc / theta) * step;
        var at = Center + Axis * ((span + height) * step + u * AxialOffset);
        var angle = span * theta + arc;
        return at + (Radial * double.Cos(angle) + Axis.Cross(Radial) * double.Sin(angle))
            * (Radius0 + u * (Radius1 - Radius0));
    }
}
