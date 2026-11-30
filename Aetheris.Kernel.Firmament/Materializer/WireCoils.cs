using System.Globalization;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static class WireCoilAuthoring
{
    private const string RadiusField = "Radius";
    private const string TurnsField = "Turns";
    private const string PitchField = "Pitch";
    private const string HeightField = "Height";
    private const string HandednessField = "Handedness";
    private const string StartPhaseField = "StartPhase";
    internal static readonly IReadOnlyList<FirmamentAuthoringField> AxisFields = FirmamentSchemaAuthoringFields.For("Helix");
    private const double ApproximationTolerance = 0.01d;

    internal static KernelResult<WireAxisCoilAir> CreateAxis(string name, int ordinal, string body, WireState input, double diameter)
    {
        var fields = new WireFormFields("Helix", body);
        if (!Length(fields, RadiusField, out var radius) || radius <= 0d) return FailAxis("wireform-coil-radius-invalid", name, "Radius must be finite and greater than zero.");
        if (!Number(fields, TurnsField, out var turns) || turns <= 0d) return FailAxis("wireform-coil-turns-invalid", name, "Turns must be finite and greater than zero.");
        var hasPitch = Length(fields, PitchField, out var pitch); var hasHeight = Length(fields, HeightField, out var height);
        if (!hasPitch && !hasHeight) return FailAxis("wireform-coil-parameters-inconsistent", name, "Specify Turns and either Pitch or Height.");
        if (hasPitch && pitch <= 0d || hasHeight && height <= 0d) return FailAxis("wireform-coil-parameters-inconsistent", name, "Pitch and Height must be greater than zero.");
        if (!hasPitch) pitch = height / turns; else if (!hasHeight) height = pitch * turns;
        else if (Math.Abs(height - pitch * turns) > 1e-8 * Math.Max(1d, height))
            return FailAxis("wireform-coil-parameters-inconsistent", name, $"Height must equal Turns × Pitch ({turns * pitch:G12} mm).");
        if (!Hand(fields, out var hand)) return FailAxis("wireform-coil-handedness-invalid", name, "Handedness must be RightHanded or LeftHanded.");
        if (!Phase(fields, out var phase)) return FailAxis("wireform-coil-start-phase-invalid", name, "StartPhase must be a finite angle.");
        if (fields.Complete() is { } fieldError) return FailAxis("wireform-fields-invalid", name, fieldError);
        var sign = hand == WireCoilHandedness.RightHanded ? 1d : -1d;
        var q = height / (2d * Math.PI * turns);
        var axis = Direction3D.Create(input.Tangent.ToVector() * q + input.Up.ToVector() * (sign * radius));
        var radial = input.Right;
        if (Math.Abs(phase) > 1e-15) { axis = Direction3D.Create(Rotate(axis.ToVector(), input.Tangent.ToVector(), phase)); radial = Direction3D.Create(Rotate(radial.ToVector(), input.Tangent.ToVector(), phase)); }
        var origin = input.Position - radial.ToVector() * radius;
        var length = Math.Sqrt(Math.Pow(2d * Math.PI * radius * turns, 2d) + height * height);
        var clearance = pitch - diameter;
        var prototype = new WireAxisCoilAir(name, ordinal, radius, turns, pitch, height, hand, phase, origin, axis, radial,
            input, input, length, clearance, ApproximationTolerance);
        var endPosition = prototype.Evaluate(1d); var endTangent = prototype.Tangent(1d);
        var endUp = WireCoilGeometry.TransportUp(input.Up, prototype.Tangent, Math.Max(32, (int)Math.Ceiling(turns * 32d)));
        var output = new WireState(endPosition, endTangent, endUp, input.AccumulatedLengthMm + length);
        return KernelResult<WireAxisCoilAir>.Success(prototype with { Output = output });
    }

    internal static KernelResult<WireSurfaceCoilAir> CreateSurface(string source, string name, int ordinal, string body, WireState input, double diameter)
    {
        var fields = new WireFormFields("SurfaceCoil", body);
        var supportName = fields.Read("Surface") ?? fields.Read("Support");
        if (string.IsNullOrWhiteSpace(supportName)) return FailSurface("wireform-surfacecoil-support-unsupported", name, "Surface must name an authored Cylinder, Frustum, Cone, or Sphere.");
        var declaration = Regex.Match(source, $@"\b(?<kind>Cylinder|Frustum|Cone|Sphere)\s+{Regex.Escape(supportName.Trim())}\s*\{{", RegexOptions.CultureInvariant);
        if (!declaration.Success) return FailSurface("wireform-surfacecoil-support-unsupported", supportName.Trim(), "Only authored analytic Cylinder, Frustum/Cone, and Sphere supports are admitted.");
        var open = source.IndexOf('{', declaration.Index); var close = MatchingBrace(source, open);
        if (close < 0) return FailSurface("wireform-surfacecoil-support-unsupported", supportName.Trim(), "Support declaration is malformed.");
        var supportBody = source[(open + 1)..close];
        var supportFields = new WireFormFields(declaration.Groups["kind"].Value, supportBody);
        supportFields.Read("Role"); var kind = declaration.Groups["kind"].Value; if (kind == "Cone") kind = "Frustum";
        if (!Number(fields, "Turns", out var turns) || turns <= 0d) return FailSurface("wireform-coil-turns-invalid", name, "Turns must be finite and greater than zero.");
        if (!Hand(fields, out var hand)) return FailSurface("wireform-coil-handedness-invalid", name, "Handedness must be RightHanded or LeftHanded.");
        if (!Phase(fields, out var phase)) return FailSurface("wireform-coil-start-phase-invalid", name, "StartPhase must be a finite angle.");
        var sideText = fields.Read("Side") ?? "Outside";
        if (!Enum.TryParse<WireSurfaceSide>(sideText, false, out var side)) return FailSurface("wireform-surfacecoil-side-invalid", name, "Side must be Outside or Inside.");
        var hasClearance = Length(fields, "Clearance", out var clearance); var hasOffset = Length(fields, "CenterlineOffset", out var offset);
        if (hasClearance == hasOffset) return FailSurface("wireform-surfacecoil-offset-invalid", name, "Specify exactly one of Clearance or CenterlineOffset.");
        if (hasClearance && clearance < 0d || hasOffset && offset <= 0d) return FailSurface("wireform-surfacecoil-offset-invalid", name, "Clearance cannot be negative and CenterlineOffset must be positive.");
        if (hasClearance) offset = diameter / 2d + clearance; else clearance = offset - diameter / 2d;
        if (clearance < -1e-9) return FailSurface("wireform-surfacecoil-offset-invalid", name, "CenterlineOffset is smaller than the wire radius and would penetrate the support.");

        double r0, r1, supportHeight, pitch = 0d, startLat = 0d, endLat = 0d;
        if (kind == "Sphere")
        {
            if (!Length(supportFields, "Radius", out r0) || r0 <= 0d) return FailSurface("wireform-surfacecoil-support-unsupported", supportName.Trim(), "Sphere Radius must be positive.");
            r1 = r0; supportHeight = 2d * r0;
            if (!Angle(fields, "StartLatitude", out startLat) || !Angle(fields, "EndLatitude", out endLat)) return FailSurface("wireform-surfacecoil-pole-singularity", name, "Sphere winding requires StartLatitude and EndLatitude.");
            if (Math.Abs(startLat) >= Math.PI / 2d - 1e-6 || Math.Abs(endLat) >= Math.PI / 2d - 1e-6)
                return FailSurface("wireform-surfacecoil-pole-singularity", name, "Latitude bounds must remain away from ±90 degrees.");
            var rho = side == WireSurfaceSide.Outside ? r0 + offset : r0 - offset;
            if (rho <= diameter / 2d) return FailSurface("wireform-surfacecoil-offset-invalid", name, "Inward sphere offset collapses the usable support.");
        }
        else
        {
            if (kind == "Cylinder")
            {
                if (!Length(supportFields, "Radius", out r0) || r0 <= 0d) return FailSurface("wireform-surfacecoil-support-unsupported", supportName.Trim(), "Cylinder Radius must be positive.");
                r1 = r0;
            }
            else
            {
                if (!Length(supportFields, "BottomRadius", out r0) || !Length(supportFields, "TopRadius", out r1) || r0 < 0d || r1 < 0d || r0 + r1 <= 0d)
                    return FailSurface("wireform-surfacecoil-support-unsupported", supportName.Trim(), "Frustum requires nonnegative BottomRadius and TopRadius.");
            }
            if (!Length(supportFields, "Height", out supportHeight) || supportHeight <= 0d) return FailSurface("wireform-surfacecoil-support-unsupported", supportName.Trim(), "Support Height must be positive.");
            if (!Length(fields, "AxialPitch", out pitch) && !Length(fields, "Pitch", out pitch) || pitch <= 0d) return FailSurface("wireform-coil-parameters-inconsistent", name, "Cylinder/frustum winding requires positive AxialPitch.");
            if (turns * pitch > supportHeight + 1e-9) return FailSurface("wireform-surfacecoil-span-invalid", name, "Turns × AxialPitch exceeds support Height.");
        }

        if (supportFields.Complete() is { } supportError) return FailSurface("wireform-fields-invalid", name, supportError);
        if (fields.Complete() is { } fieldError) return FailSurface("wireform-fields-invalid", name, fieldError);
        var sign = hand == WireCoilHandedness.RightHanded ? 1d : -1d;
        Direction3D axis, radial, longitude, latitude; Point3D origin;
        if (kind == "Sphere")
        {
            var rho = side == WireSurfaceSide.Outside ? r0 + offset : r0 - offset;
            var a = sign * 2d * Math.PI * turns * rho * Math.Cos(startLat); var b = (endLat - startLat) * rho; var norm = Math.Sqrt(a * a + b * b);
            var e0 = input.Up; var right = input.Right;
            longitude = Direction3D.Create(input.Tangent.ToVector() * (a / norm) + right.ToVector() * (b / norm));
            axis = Direction3D.Create(input.Tangent.ToVector() * (b / norm) - right.ToVector() * (a / norm));
            latitude = axis;
            radial = e0;
            var radialAtStart = e0.ToVector() * Math.Cos(startLat) + axis.ToVector() * Math.Sin(startLat);
            if (Math.Abs(phase) > 1e-15) { radial = Direction3D.Create(Rotate(radial.ToVector(), input.Tangent.ToVector(), phase)); longitude = Direction3D.Create(Rotate(longitude.ToVector(), input.Tangent.ToVector(), phase)); axis = Direction3D.Create(Rotate(axis.ToVector(), input.Tangent.ToVector(), phase)); latitude = axis; radialAtStart = radial.ToVector() * Math.Cos(startLat) + axis.ToVector() * Math.Sin(startLat); }
            origin = input.Position - radialAtStart * rho;
        }
        else
        {
            var slope = (r1 - r0) / supportHeight; var normalScale = Math.Sqrt(1d + slope * slope); var sideSign = side == WireSurfaceSide.Outside ? 1d : -1d;
            var effectiveR0 = r0 + sideSign * offset / normalScale; var effectiveR1 = r1 + sideSign * offset / normalScale;
            if (effectiveR0 <= diameter / 2d || effectiveR1 <= diameter / 2d) return FailSurface("wireform-surfacecoil-offset-invalid", name, "Offset frustum/cylinder radius collapses or inverts.");
            var c = (effectiveR1 - effectiveR0) * pitch * turns / supportHeight; var a = sign * 2d * Math.PI * turns * effectiveR0; var b = pitch * turns;
            var nominalRadial = input.Right; var nominalAxis = input.Up; var nominalCirc = Direction3D.Create(WireFormAuthoring.Cross(nominalAxis.ToVector(), nominalRadial.ToVector()));
            var derivative = nominalRadial.ToVector() * c + nominalCirc.ToVector() * a + nominalAxis.ToVector() * b;
            radial = Direction3D.Create(WireCoilGeometry.RotateFromTo(nominalRadial.ToVector(), derivative, input.Tangent.ToVector()));
            axis = Direction3D.Create(WireCoilGeometry.RotateFromTo(nominalAxis.ToVector(), derivative, input.Tangent.ToVector()));
            longitude = Direction3D.Create(WireFormAuthoring.Cross(axis.ToVector(), radial.ToVector())); latitude = axis;
            if (Math.Abs(phase) > 1e-15) { radial = Direction3D.Create(Rotate(radial.ToVector(), input.Tangent.ToVector(), phase)); axis = Direction3D.Create(Rotate(axis.ToVector(), input.Tangent.ToVector(), phase)); longitude = Direction3D.Create(WireFormAuthoring.Cross(axis.ToVector(), radial.ToVector())); latitude = axis; }
            var axialShift = -sideSign * slope * offset / normalScale;
            origin = input.Position - radial.ToVector() * effectiveR0 - axis.ToVector() * axialShift;
            r0 = effectiveR0; r1 = effectiveR1;
        }

        var prototype = new WireSurfaceCoilAir(name, ordinal, supportName.Trim(), kind, side, clearance, offset, turns, pitch,
            startLat, endLat, hand, phase, r0, r1, supportHeight, origin, axis, radial, longitude, latitude,
            input, input, 0d, 0d, clearance, ApproximationTolerance);
        var length = WireCoilGeometry.IntegrateLength(prototype); var self = WireCoilGeometry.MeasureSelfClearance(prototype, diameter);
        var endUp = WireCoilGeometry.TransportUp(input.Up, prototype.Tangent, Math.Max(64, (int)Math.Ceiling(turns * 48d)));
        var output = new WireState(prototype.Evaluate(1d), prototype.Tangent(1d), endUp, input.AccumulatedLengthMm + length);
        return KernelResult<WireSurfaceCoilAir>.Success(prototype with { LengthMm = length, MinimumSelfClearanceMm = self, Output = output });
    }

    private static bool Length(WireFormFields fields, string name, out double value) => WireFormAuthoring.TryLength(fields.Read(name), out value);
    private static bool Angle(WireFormFields fields, string name, out double value) => WireFormAuthoring.TryAngle(fields.Read(name), out value);
    private static bool Number(WireFormFields fields, string name, out double value) => double.TryParse(fields.Read(name), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    private static bool Hand(WireFormFields fields, out WireCoilHandedness hand) => Enum.TryParse(fields.Read(HandednessField) ?? "RightHanded", false, out hand);
    private static bool Phase(WireFormFields fields, out double phase) { var text = fields.Read(StartPhaseField); if (text is null) { phase = 0d; return true; } return WireFormAuthoring.TryAngle(text, out phase); }
    private static int MatchingBrace(string source, int open) { var depth = 0; for (var i = open; i >= 0 && i < source.Length; i++) { if (source[i] == '{') depth++; else if (source[i] == '}' && --depth == 0) return i; } return -1; }
    private static Vector3D Rotate(Vector3D v, Vector3D a, double angle) => v * Math.Cos(angle) + WireFormAuthoring.Cross(a, v) * Math.Sin(angle) + a * (WireFormAuthoring.Dot(a, v) * (1d - Math.Cos(angle)));
    private static KernelResult<WireAxisCoilAir> FailAxis(string code, string name, string message) => KernelResult<WireAxisCoilAir>.Failure([Diagnostic($"{code}:{name}: {message}")]);
    private static KernelResult<WireSurfaceCoilAir> FailSurface(string code, string name, string message) => KernelResult<WireSurfaceCoilAir>.Failure([Diagnostic($"{code}:{name}: {message}")]);
    private static Core.Diagnostics.KernelDiagnostic Diagnostic(string message) => new(Core.Diagnostics.KernelDiagnosticCode.ValidationFailed, Core.Diagnostics.KernelDiagnosticSeverity.Error, message, "FirmamentV2.WireForm.Coil");
}

public static class WireCoilGeometry
{
    public static Point3D EvaluateAxis(WireAxisCoilAir coil, double t)
    {
        var helix = AxisHelix(coil);
        return helix.Evaluate(helix.EndAngleRadians * Math.Clamp(t, 0d, 1d));
    }
    public static Direction3D TangentAxis(WireAxisCoilAir coil, double t)
    {
        var helix = AxisHelix(coil);
        return Direction3D.Create(helix.Derivative(helix.EndAngleRadians * Math.Clamp(t, 0d, 1d)));
    }
    private static CylindricalHelix3 AxisHelix(WireAxisCoilAir coil) => new(
        coil.AxisOrigin, coil.Axis, coil.StartRadial, coil.RadiusMm, coil.HeightMm / coil.Turns,
        0d, 0d, 2d * Math.PI * coil.Turns, coil.Handedness == WireCoilHandedness.RightHanded);
    public static Point3D EvaluateSurface(WireSurfaceCoilAir coil, double t)
    {
        t = Math.Clamp(t, 0d, 1d); var sign = coil.Handedness == WireCoilHandedness.RightHanded ? 1d : -1d; var theta = sign * 2d * Math.PI * coil.Turns * t;
        if (coil.SupportKind == "Sphere")
        {
            var rho = coil.Side == WireSurfaceSide.Outside ? coil.SupportRadius0Mm + coil.CenterlineOffsetMm : coil.SupportRadius0Mm - coil.CenterlineOffsetMm;
            var lat = coil.StartLatitudeRadians + (coil.EndLatitudeRadians - coil.StartLatitudeRadians) * t;
            var equator = Rotate(coil.StartRadial.ToVector(), coil.SupportAxis.ToVector(), theta);
            return coil.SupportOrigin + (equator * Math.Cos(lat) + coil.SupportAxis.ToVector() * Math.Sin(lat)) * rho;
        }
        var r = coil.SupportRadius0Mm + (coil.SupportRadius1Mm - coil.SupportRadius0Mm) * (coil.AxialPitchMm * coil.Turns * t / coil.SupportHeightMm);
        return coil.SupportOrigin + Rotate(coil.StartRadial.ToVector(), coil.SupportAxis.ToVector(), theta) * r + coil.SupportAxis.ToVector() * (coil.AxialPitchMm * coil.Turns * t);
    }
    public static Direction3D TangentSurface(WireSurfaceCoilAir coil, double t)
    {
        const double h = 1e-6; var a = EvaluateSurface(coil, Math.Max(0d, t - h)); var b = EvaluateSurface(coil, Math.Min(1d, t + h)); return Direction3D.Create(b - a);
    }
    public static double IntegrateLength(WireCoilAir coil)
    {
        const int n = 4096; var total = 0d; var p = coil.Evaluate(0d); for (var i = 1; i <= n; i++) { var q = coil.Evaluate((double)i / n); total += (q - p).Length; p = q; } return total;
    }
    public static double MeasureSelfClearance(WireCoilAir coil, double diameter)
    {
        var count = Math.Max(256, (int)Math.Ceiling(coil.Turns * 128d)); var points = Enumerable.Range(0, count + 1).Select(i => coil.Evaluate((double)i / count)).ToArray(); var exclusion = Math.Max(2, (int)Math.Floor(count / coil.Turns * .6d)); var best = double.PositiveInfinity;
        for (var i = 0; i < points.Length; i++) for (var j = i + exclusion; j < points.Length; j++) best = Math.Min(best, (points[i] - points[j]).Length);
        return best - diameter;
    }
    public static (double MaxMm, double RmsMm) MeasureCenterlineApproximation(WireCoilAir coil, int segments) => WireEvaluablePathGeometry.MeasureCenterlineApproximation(coil, segments);
    public static Direction3D TransportUp(Direction3D initial, Func<double, Direction3D> tangent, int count)
    {
        var up = initial.ToVector(); var previous = tangent(0d).ToVector(); for (var i = 1; i <= count; i++) { var next = tangent((double)i / count).ToVector(); up = RotateFromTo(up, previous, next); up -= next * WireFormAuthoring.Dot(up, next); up = Direction3D.Create(up).ToVector(); previous = next; } return Direction3D.Create(up);
    }
    internal static Vector3D RotateFromTo(Vector3D value, Vector3D from, Vector3D to)
    {
        var f = Direction3D.Create(from).ToVector(); var t = Direction3D.Create(to).ToVector(); var dot = Math.Clamp(WireFormAuthoring.Dot(f, t), -1d, 1d); if (dot > 1d - 1e-14) return value;
        var cross = WireFormAuthoring.Cross(f, t); if (cross.Length < 1e-12) { var seed = Math.Abs(f.X) < .8 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0); cross = WireFormAuthoring.Cross(f, seed); }
        return Rotate(value, Direction3D.Create(cross).ToVector(), Math.Acos(dot));
    }
    internal static Vector3D Rotate(Vector3D v, Vector3D a, double angle) => v * Math.Cos(angle) + WireFormAuthoring.Cross(a, v) * Math.Sin(angle) + a * (WireFormAuthoring.Dot(a, v) * (1d - Math.Cos(angle)));
}

public static class WireEvaluablePathGeometry
{
    public static (double MaxMm, double RmsMm) MeasureCenterlineApproximation(WireEvaluablePathAir path, int segments)
    {
        var squared = 0d; var maximum = 0d; var count = 0;
        for (var segment = 0; segment < segments; segment++)
        {
            var t0 = (double)segment / segments; var t1 = (double)(segment + 1) / segments; var p0 = path.Evaluate(t0); var p1 = path.Evaluate(t1); var chord = (p1 - p0).Length;
            var d0 = path is WireKnotPathAir knot0 ? WireKnotGeometry.Derivative(knot0, t0) / segments : path.Tangent(t0).ToVector() * chord;
            var d1 = path is WireKnotPathAir knot1 ? WireKnotGeometry.Derivative(knot1, t1) / segments : path.Tangent(t1).ToVector() * chord;
            var controls = new[] { p0, p0 + d0 / 3d, p1 - d1 / 3d, p1 };
            foreach (var local in new[] { .25d, .5d, .75d }) { var inverse = 1d - local; var approximate = new Point3D(controls[0].X * inverse * inverse * inverse + 3d * controls[1].X * inverse * inverse * local + 3d * controls[2].X * inverse * local * local + controls[3].X * local * local * local, controls[0].Y * inverse * inverse * inverse + 3d * controls[1].Y * inverse * inverse * local + 3d * controls[2].Y * inverse * local * local + controls[3].Y * local * local * local, controls[0].Z * inverse * inverse * inverse + 3d * controls[1].Z * inverse * inverse * local + 3d * controls[2].Z * inverse * local * local + controls[3].Z * local * local * local); var exact = path.Evaluate(t0 + (t1 - t0) * local); var error = (approximate - exact).Length; maximum = Math.Max(maximum, error); squared += error * error; count++; }
        }
        return (maximum, Math.Sqrt(squared / count));
    }
}

internal static class WireCoilBRepMaterializer
{
    private sealed record Station(Point3D Point, Direction3D Tangent, Direction3D Up, double StepLength);

    internal static int StandaloneHelixSpanCount(WireAxisCoilAir helix) => Math.Max(1, (int)Math.Ceiling(helix.Turns * 8d));

    internal static (double MaxMm, double RmsMm) MeasureStandaloneHelixCenterline(WireAxisCoilAir helix)
        => new HelixTube(helix).MeasureCenterline();

    internal static KernelResult<WireFormBuildResult> Build(WireFormFeatureAir feature)
    {
        try
        {
            var stationPhase = BuildPerfTrace.Phase("coil.helix-samples-and-frames");
            var screw = feature.Operations is [WireAxisCoilAir helix] ? new HelixTube(helix) : null;
            var stations = screw?.Stations() ?? Stations(feature);
            stationPhase.Dispose();
            BuildPerfTrace.Count("coil.stations", stations.Count);
            BuildPerfTrace.Count("coil.section-quadrants", 4);
            var brepPhase = BuildPerfTrace.Phase("coil.sweep-surfaces-and-topology");
            var r = feature.WireRadiusMm; var builder = new TopologyBuilder(); var geometry = new BrepGeometryStore(); var bindings = new BrepBindingModel(); var points = new Dictionary<VertexId, Point3D>(); var curves = 1; var surfaces = 1;
            var vertices = new VertexId[stations.Count, 4]; var rings = new EdgeId[stations.Count, 4]; var ringControls = new Point3D[stations.Count, 4][];
            for (var i = 0; i < stations.Count; i++)
            {
                var right = Direction3D.Create(WireFormAuthoring.Cross(stations[i].Tangent.ToVector(), stations[i].Up.ToVector()));
                for (var q = 0; q < 4; q++)
                {
                    var controls = screw is null
                        ? Quarter(stations[i].Point, stations[i].Up, right, r, q)
                        : HelixTube.Quarter(stations[i].Point, stations[i].Up.ToVector(), right.ToVector(), r, q);
                    ringControls[i, q] = controls;
                    vertices[i, q] = builder.AddVertex(); points[vertices[i, q]] = controls[0];
                }
                for (var q = 0; q < 4; q++)
                {
                    rings[i, q] = builder.AddEdge(vertices[i, q], vertices[i, (q + 1) % 4]); var spline = Bezier(ringControls[i, q]); geometry.AddCurve(new(curves), CurveGeometry.FromBSpline(spline)); bindings.AddEdgeBinding(new(rings[i, q], new(curves++), new ParameterInterval(0, 1)));
                }
            }
            var faces = new List<FaceId>();
            for (var i = 0; i + 1 < stations.Count; i++)
            {
                var nets = new Point3D[4][][];
                for (var q = 0; q < 4; q++)
                    nets[q] = screw is null
                        ? TransportedPatch(stations[i], stations[i + 1], r, q)
                        : screw.Patch(ringControls[i, q], ringControls[i + 1, q]);
                var longitudinal = new EdgeId[4];
                for (var q = 0; q < 4; q++) { longitudinal[q] = builder.AddEdge(vertices[i, q], vertices[i + 1, q]); var spline = Bezier(nets[q].Select(row => row[0]).ToArray()); geometry.AddCurve(new(curves), CurveGeometry.FromBSpline(spline)); bindings.AddEdgeBinding(new(longitudinal[q], new(curves++), new ParameterInterval(0, 1))); }
                for (var q = 0; q < 4; q++) { var net = nets[q]; var uCount = net.Length; var vCount = net[0].Length; var surface = new BSplineSurfaceWithKnots(uCount - 1, vCount - 1, net, "UNSPECIFIED", false, false, false, [uCount, uCount], [vCount, vCount], [0d, 1d], [0d, 1d], "UNSPECIFIED"); geometry.AddSurface(new(surfaces), SurfaceGeometry.FromBSplineSurfaceWithKnots(surface)); // The net runs along the wire in u and counter-clockwise about it in v, so its normal points into the
                    // wire: the face is opposed to its surface, and its loop runs the other way round the patch.
                    var face = AddFace(builder, [(rings[i, q], false), (longitudinal[(q + 1) % 4], false), (rings[i + 1, q], true), (longitudinal[q], true)]); bindings.AddFaceBinding(new(face, new(surfaces++), IsAlignedWithSurface: false)); faces.Add(face); }
            }
            var startPlane = new PlaneSurface(stations[0].Point, Direction3D.Create(stations[0].Tangent.ToVector() * -1d), stations[0].Up); var endPlane = new PlaneSurface(stations[^1].Point, stations[^1].Tangent, stations[^1].Up);
            var start = AddFace(builder, Enumerable.Range(0, 4).Select(q => (rings[0, 3 - q], true)).ToArray()); geometry.AddSurface(new(surfaces), SurfaceGeometry.FromPlane(startPlane)); bindings.AddFaceBinding(new(start, new(surfaces++))); faces.Add(start);
            var end = AddFace(builder, Enumerable.Range(0, 4).Select(q => (rings[stations.Count - 1, q], false)).ToArray()); geometry.AddSurface(new(surfaces), SurfaceGeometry.FromPlane(endPlane)); bindings.AddFaceBinding(new(end, new(surfaces++))); faces.Add(end);
            var shell = builder.AddShell(faces); builder.AddBody([shell]); var body = new BrepBody(builder.Model, geometry, bindings, points);
            brepPhase.Dispose();
            var validationPhase = BuildPerfTrace.Phase("coil.brep-binding-validation");
            var validation = BrepBindingValidator.Validate(body, true);
            validationPhase.Dispose();
            if (!validation.IsSuccess) return KernelResult<WireFormBuildResult>.Failure(validation.Diagnostics);
            var samples = stations.Select(x => x.Point).ToArray(); var bounds = new[] { samples.Min(p => p.X) - r, samples.Min(p => p.Y) - r, samples.Min(p => p.Z) - r, samples.Max(p => p.X) + r, samples.Max(p => p.Y) + r, samples.Max(p => p.Z) + r };
            var volume = Math.PI * r * r * feature.TotalWireLengthMm; var mass = volume * 1e-9 * feature.Material.Structural!.Density.SiValue;
            return KernelResult<WireFormBuildResult>.Success(new(feature, body, volume, mass, bounds,
                ["wireform-coil-evaluable-centerline-authority",
                    screw is null ? "wireform-coil-parallel-transport" : "wireform-helix-screw-transport",
                    "wireform-coil-non-rational-bspline-sweep", "wireform-coil-deterministic-approximation"]));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return KernelResult<WireFormBuildResult>.Failure([new(Core.Diagnostics.KernelDiagnosticCode.ValidationFailed, Core.Diagnostics.KernelDiagnosticSeverity.Error, "wireform-coil-brep-construction-failed: " + ex.Message, "FirmamentV2.WireForm.Coil")]); }
    }
    private static List<Station> Stations(WireFormFeatureAir feature)
    {
        var raw = new List<(Point3D P, Direction3D T, double Ds)>();
        foreach (var op in feature.Operations)
        {
            var n = op switch { WireStraightAir => 1, WireBendAir b => Math.Max(1, (int)Math.Ceiling(Math.Abs(b.AngleRadians) / (Math.PI / 16d))), WireCoilAir c => Math.Max(16, (int)Math.Ceiling(c.Turns * 32d)), _ => 1 };
            for (var i = raw.Count == 0 ? 0 : 1; i <= n; i++) { var t = (double)i / n; var p = op switch { WireStraightAir s => s.Input.Position + (s.Output.Position - s.Input.Position) * t, WireBendAir b => b.Center + WireCoilGeometry.Rotate(b.StartRadial.ToVector(), b.PlaneNormal.ToVector(), Math.Abs(b.AngleRadians) * t) * b.RadiusMm, WireCoilAir c => c.Evaluate(t), _ => op.Input.Position }; var tangent = op switch { WireStraightAir s => s.Input.Tangent, WireBendAir b => Direction3D.Create(WireCoilGeometry.Rotate(b.Input.Tangent.ToVector(), b.PlaneNormal.ToVector(), Math.Abs(b.AngleRadians) * t)), WireCoilAir c => c.Tangent(t), _ => op.Input.Tangent }; raw.Add((p, tangent, op.LengthMm / n)); }
        }
        var result = new List<Station>(); var up = feature.StartState.Up; Direction3D? previous = null; foreach (var item in raw) { if (previous is { } prior) up = Direction3D.Create(WireCoilGeometry.RotateFromTo(up.ToVector(), prior.ToVector(), item.T.ToVector())); up = Direction3D.Create(up.ToVector() - item.T.ToVector() * WireFormAuthoring.Dot(up.ToVector(), item.T.ToVector())); result.Add(new(item.P, item.T, up, item.Ds)); previous = item.T; } return result;
    }
    private static Point3D[][] TransportedPatch(Station start, Station end, double radius, int quarter)
    {
        var chord = (end.Point - start.Point).Length;
        Point3D[] center = [start.Point, start.Point + start.Tangent.ToVector() * (chord / 3d),
            end.Point - end.Tangent.ToVector() * (chord / 3d), end.Point];
        var net = new Point3D[center.Length][];
        for (var u = 0; u < center.Length; u++)
        {
            var alpha = u / 3d;
            var up = Direction3D.Create(start.Up.ToVector() * (1d - alpha) + end.Up.ToVector() * alpha);
            var tangent = Direction3D.Create(start.Tangent.ToVector() * (1d - alpha) + end.Tangent.ToVector() * alpha);
            up = Direction3D.Create(up.ToVector() - tangent.ToVector() * up.ToVector().Dot(tangent.ToVector()));
            var right = Direction3D.Create(tangent.ToVector().Cross(up.ToVector()));
            net[u] = Quarter(center[u], up, right, radius, quarter);
        }
        return net;
    }

    // The normal disk of a single axis helix follows the same screw motion as its center.
    // Screw transport is free to rotate the circular section about the tangent. The authored
    // rotation-minimizing terminal frame remains the semantic frame for adjoining operations.
    private sealed class HelixTube(WireAxisCoilAir helix)
    {
        // STEP import certifies polynomial Bézier boundary lifts up to degree eight.
        private const int Degree = 8;
        private const double MidpointWeight = 70d; // C(8, 4)
        private static readonly int[] OtherMidpointWeights = [1, 8, 28, 56, 0, 56, 28, 8, 1];
        private static readonly (double X, double Y)[] UnitQuarter = BuildUnitQuarter();
        private readonly int _spans = StandaloneHelixSpanCount(helix);
        private readonly Vector3D _axis = helix.Axis.ToVector();
        private readonly double _angle = 2d * Math.PI * helix.Turns
            * (helix.Handedness == WireCoilHandedness.RightHanded ? 1d : -1d);

        public List<Station> Stations()
        {
            var stations = new List<Station>(_spans + 1);
            for (var i = 0; i <= _spans; i++)
            {
                var t = (double)i / _spans;
                var up = Direction3D.Create(WireCoilGeometry.Rotate(helix.Input.Up.ToVector(), _axis, _angle * t));
                stations.Add(new(helix.Evaluate(t), helix.Tangent(t), up, helix.LengthMm / _spans));
            }
            return stations;
        }

        public Point3D[][] Patch(Point3D[] start, Point3D[] end)
        {
            // Match the first three derivatives at both ends and interpolate the midpoint.
            // Each span turns by at most 45 degrees.
            var net = Enumerable.Range(0, Degree + 1).Select(_ => new Point3D[start.Length]).ToArray();
            var turn = _angle / _spans;
            var rise = _axis * (helix.HeightMm / _spans);
            for (var j = 0; j < start.Length; j++)
            {
                WriteEndpoint(net, j, start[j], turn, rise, 0, 1);
                WriteEndpoint(net, j, end[j], -turn, -rise, Degree, -1);
                var midpoint = helix.AxisOrigin
                    + WireCoilGeometry.Rotate(start[j] - helix.AxisOrigin, _axis, turn / 2d) + rise / 2d;
                var weightedOffset = Vector3D.Zero;
                for (var i = 0; i <= Degree; i++)
                    if (OtherMidpointWeights[i] != 0)
                        weightedOffset += (net[i][j] - midpoint) * OtherMidpointWeights[i];
                net[Degree / 2][j] = midpoint - weightedOffset / MidpointWeight;
            }
            return net;
        }

        public (double MaxMm, double RmsMm) MeasureCenterline()
        {
            var max = 0d;
            var squared = 0d;
            var start = helix.Evaluate(0d);
            for (var i = 0; i < _spans; i++)
            {
                var end = helix.Evaluate((i + 1d) / _spans);
                var curve = Bezier(Patch([start], [end]).Select(row => row[0]).ToArray());
                foreach (var u in new[] { 0.25d, 0.5d, 0.75d })
                {
                    var error = (curve.Evaluate(u) - helix.Evaluate((i + u) / _spans)).Length;
                    max = Math.Max(max, error);
                    squared += error * error;
                }
                start = end;
            }
            return (max, Math.Sqrt(squared / (3d * _spans)));
        }

        private void WriteEndpoint(Point3D[][] net, int column, Point3D point, double turn, Vector3D rise, int index, int direction)
        {
            // Convert the local screw derivatives to Bernstein forward differences.
            var tangent = _axis.Cross(point - helix.AxisOrigin) * turn;
            var second = _axis.Cross(tangent) * turn;
            var third = _axis.Cross(second) * turn;
            var d1 = (tangent + rise) / Degree;
            var d2 = second / (Degree * (Degree - 1d));
            var d3 = third / (Degree * (Degree - 1d) * (Degree - 2d));
            net[index][column] = point;
            net[index + direction][column] = point + d1;
            net[index + 2 * direction][column] = point + d1 * 2d + d2;
            net[index + 3 * direction][column] = point + d1 * 3d + d2 * 3d + d3;
        }

        public static Point3D[] Quarter(Point3D center, Vector3D up, Vector3D right, double radius, int quarter)
        {
            var (x, y) = quarter switch
            {
                0 => (up, right),
                1 => (right, -up),
                2 => (-up, -right),
                _ => (-right, up),
            };
            return UnitQuarter.Select(p => center + (x * p.X + y * p.Y) * radius).ToArray();
        }

        private static (double X, double Y)[] BuildUnitQuarter()
        {
            // Approximate (cos(t*pi/2), sin(t*pi/2)) with the same endpoint and midpoint
            // constraints. Swapping x and y and reversing gives the other endpoint jet.
            const double n = Degree;
            var angle = Math.PI / 2d;
            var first = angle / n;
            var second = angle * angle / (n * (n - 1d));
            var third = second * angle / (n - 2d);
            (double X, double Y)[] start =
            [
                (1d, 0d),
                (1d, first),
                (1d - second, 2d * first),
                (1d - 3d * second, 3d * first - third),
            ];
            var midpoint = Math.Sqrt(0.5d);
            var weightedOffset = start.Select((p, i) => ((p.X - midpoint) + (p.Y - midpoint))
                * OtherMidpointWeights[i]).Sum();
            var middleControl = midpoint - weightedOffset / MidpointWeight;
            return [.. start, (middleControl, middleControl), .. start.Reverse().Select(p => (p.Y, p.X))];
        }
    }
    private static Point3D[] Quarter(Point3D center, Direction3D up, Direction3D right, double radius, int quarter) { var a = quarter * Math.PI / 2d; var b = a + Math.PI / 2d; const double k = .5522847498307936; Vector3D E(double x) => up.ToVector() * Math.Cos(x) + right.ToVector() * Math.Sin(x); Vector3D D(double x) => up.ToVector() * -Math.Sin(x) + right.ToVector() * Math.Cos(x); return [center + E(a) * radius, center + (E(a) + D(a) * k) * radius, center + (E(b) - D(b) * k) * radius, center + E(b) * radius]; }
    private static BSpline3Curve Bezier(IReadOnlyList<Point3D> controls)
        => new(controls.Count - 1, controls, [controls.Count, controls.Count], [0d, 1d], "UNSPECIFIED", false, false, "UNSPECIFIED");
    private static FaceId AddFace(TopologyBuilder builder, IReadOnlyList<(EdgeId Edge, bool Reversed)> uses) { var loop = builder.AllocateLoopId(); var ids = uses.Select(_ => builder.AllocateCoedgeId()).ToArray(); for (var i = 0; i < uses.Count; i++) builder.AddCoedge(new(ids[i], uses[i].Edge, loop, ids[(i + 1) % ids.Length], ids[(i + ids.Length - 1) % ids.Length], uses[i].Reversed)); builder.AddLoop(new Loop(loop, ids)); return builder.AddFace([loop]); }
}
