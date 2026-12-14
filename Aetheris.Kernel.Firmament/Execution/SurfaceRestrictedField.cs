using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;

namespace Aetheris.Kernel.Firmament.Execution;

internal enum SurfaceRestrictedFieldStatus
{
    Ready,
    Deferred,
    Unsupported,
    Invalid
}

internal enum SubtractOperandSide
{
    Left,
    Right
}

internal enum RestrictedFieldSignClassification
{
    InsideOpposite,
    OutsideOpposite,
    Boundary
}

internal readonly record struct RestrictedDomain2D(double UMin, double UMax, double VMin, double VMax)
{
    internal bool Contains(double u, double v) => u >= UMin && u <= UMax && v >= VMin && v <= VMax;
}

internal abstract record RestrictedSurface
{
    internal RestrictedDomain2D Domain => new(0, 1, 0, 1);
    internal abstract Point3D Evaluate(double u, double v);
    internal abstract SdfBounds Bounds(RestrictedDomain2D cell);

    protected static SdfBounds Corners(Point3D a, Point3D b, Point3D c, Point3D d)
        => SdfBounds.Union(SdfBounds.Union(new(a, a), new(b, b)), SdfBounds.Union(new(c, c), new(d, d)));
}

internal sealed record PlanarRectangleParameterization(
    Point3D Corner00, Vector3D UVector, Vector3D VVector) : RestrictedSurface
{
    internal override Point3D Evaluate(double u, double v) => Corner00 + (UVector * u) + (VVector * v);
    internal override SdfBounds Bounds(RestrictedDomain2D cell)
        => Corners(Evaluate(cell.UMin, cell.VMin), Evaluate(cell.UMax, cell.VMin),
            Evaluate(cell.UMin, cell.VMax), Evaluate(cell.UMax, cell.VMax));
}

internal sealed record CylinderWallParameterization(
    Point3D Bottom, Vector3D Axis, Vector3D X, Vector3D Y) : RestrictedSurface
{
    internal override Point3D Evaluate(double u, double v)
    {
        var (sin, cos) = double.SinCos(u == 1 ? 0 : double.Tau * u);
        return Bottom + Axis * v + X * cos + Y * sin;
    }

    internal override SdfBounds Bounds(RestrictedDomain2D cell)
    {
        // Endpoints alone miss extrema even on short arcs of a tilted cylinder.
        // Each world coordinate has two stationary angles per revolution.
        var bounds = Corners(Evaluate(cell.UMin, cell.VMin), Evaluate(cell.UMax, cell.VMin),
            Evaluate(cell.UMin, cell.VMax), Evaluate(cell.UMax, cell.VMax));
        IncludeExtrema(X.X, Y.X);
        IncludeExtrema(X.Y, Y.Y);
        IncludeExtrema(X.Z, Y.Z);
        return bounds;

        void IncludeExtrema(double x, double y)
        {
            if (x == 0 && y == 0) return;
            var u = double.Atan2(y, x) / double.Tau;
            if (u < 0) u += 0.5;
            Include(u);
            Include(u + 0.5);
        }

        void Include(double u)
        {
            if (u <= cell.UMin || u >= cell.UMax) return;
            var a = Evaluate(u, cell.VMin);
            var b = Evaluate(u, cell.VMax);
            bounds = SdfBounds.Union(bounds, SdfBounds.Union(new(a, a), new(b, b)));
        }
    }
}

internal sealed record RestrictedFieldSample(
    double U,
    double V,
    Point3D Point,
    double Value,
    RestrictedFieldSignClassification SignClassification,
    IReadOnlyList<string> Diagnostics);

internal sealed record SurfaceRestrictedField(
    SourceSurfaceDescriptor SourceSurface,
    RestrictedSurface? Parameterization,
    SdfTape? OppositeTape,
    SurfaceRestrictedFieldStatus Status,
    IReadOnlyList<string> Diagnostics)
{
    internal RestrictedFieldSample Evaluate(double u, double v, ToleranceContext? tolerance = null)
    {
        var diag = new List<string>();
        if (Status != SurfaceRestrictedFieldStatus.Ready || Parameterization is null || OppositeTape is null)
        {
            diag.Add("restricted-field-not-ready");
            return new RestrictedFieldSample(u, v, Point3D.Origin, double.NaN, RestrictedFieldSignClassification.Boundary, diag);
        }

        var domain = Parameterization.Domain;
        if (!domain.Contains(u, v))
        {
            diag.Add("sample-outside-domain");
        }

        var point = Parameterization.Evaluate(u, v);
        var value = OppositeTape.Evaluate(point);
        var tol = tolerance ?? ToleranceContext.Default;
        var sign = double.Abs(value) <= tol.Linear
            ? RestrictedFieldSignClassification.Boundary
            : value < 0d ? RestrictedFieldSignClassification.InsideOpposite : RestrictedFieldSignClassification.OutsideOpposite;
        diag.Add("evaluation-available");
        return new RestrictedFieldSample(u, v, point, value, sign, diag);
    }
}

internal static class SurfaceRestrictedFieldFactory
{
    internal static SurfaceRestrictedField ForSubtractSource(SdfSubtractNode root, SourceSurfaceDescriptor source, SubtractOperandSide side)
    {
        var opposite = side == SubtractOperandSide.Left ? root.Right : root.Left;
        var routing = side == SubtractOperandSide.Left ? "opposite-operand-selected:right" : "opposite-operand-selected:left";
        return ForSourceAndOpposite(source, opposite, routing);
    }

    internal static SurfaceRestrictedField ForSourceAndOpposite(SourceSurfaceDescriptor source, SdfNode opposite, string routingDiagnostic)
    {
        var diagnostics = new List<string>();
        RestrictedSurface parameterization;
        if (source.Family == SurfacePatchFamily.Cylindrical && source.CylindricalGeometryEvidence is { } wall)
        {
            var x = source.Transform.Apply(new Vector3D(1, 0, 0));
            var y = source.Transform.Apply(new Vector3D(0, 1, 0));
            var axis = wall.TopCenter - wall.BottomCenter;
            if (!(x.Length > 0 && y.Length > 0 && axis.Length > 0 && wall.Radius > 0) ||
                double.Abs(x.Dot(y)) > 1e-10 * x.Length * y.Length ||
                double.Abs(axis.Dot(x)) > 1e-10 * axis.Length * x.Length ||
                double.Abs(axis.Dot(y)) > 1e-10 * axis.Length * y.Length)
                return new(source, null, null, SurfaceRestrictedFieldStatus.Unsupported, ["unsupported-cylinder-frame"]);
            parameterization = new CylinderWallParameterization(wall.BottomCenter, axis,
                x * (wall.Radius / x.Length), y * (wall.Radius / y.Length));
            diagnostics.Add("cylinder-wall-parameterization-constructed");
        }
        else if (TryBuildPlanarRectangle(source, out var plane, out var parameterizationDiagnostic))
        {
            parameterization = plane;
            diagnostics.Add("planar-rectangle-parameterization-constructed");
        }
        else
        {
            diagnostics.Add(parameterizationDiagnostic);
            diagnostics.Add("export-materialization-unchanged");
            return new SurfaceRestrictedField(source, null, null, SurfaceRestrictedFieldStatus.Unsupported, diagnostics);
        }

        diagnostics.Add(routingDiagnostic);

        try
        {
            var tape = SdfTapeLowerer.Lower(opposite);
            diagnostics.Add("opposite-tape-lowered");
            diagnostics.Add("evaluation-available");
            diagnostics.Add("interval-discovery-available");
            diagnostics.Add("export-materialization-unchanged");
            return new SurfaceRestrictedField(source, parameterization, tape, SurfaceRestrictedFieldStatus.Ready, diagnostics);
        }
        catch (Exception ex)
        {
            diagnostics.Add($"opposite-tape-lowering-failed:{ex.GetType().Name}");
            diagnostics.Add("export-materialization-unchanged");
            return new SurfaceRestrictedField(source, parameterization, null, SurfaceRestrictedFieldStatus.Deferred, diagnostics);
        }
    }

    private static bool TryBuildPlanarRectangle(SourceSurfaceDescriptor source, out PlanarRectangleParameterization parameterization, out string diagnostic)
    {
        parameterization = null!;
        if (source.Family != SurfacePatchFamily.Planar)
        {
            diagnostic = "source-surface-unsupported:non-planar";
            return false;
        }

        if (source.BoundedPlanarGeometry is not { } bounded)
        {
            diagnostic = "bounded-rectangle-missing";
            return false;
        }

        if (bounded.Kind != BoundedPlanarPatchGeometryKind.Rectangle)
        {
            diagnostic = $"source-surface-unsupported:bounded-kind-{bounded.Kind}";
            return false;
        }

        var u = bounded.Corner10 - bounded.Corner00;
        var v = bounded.Corner01 - bounded.Corner00;
        if (u.Length <= 1e-12d || v.Length <= 1e-12d)
        {
            diagnostic = "invalid-planar-rectangle-degenerate-vectors";
            return false;
        }

        var normal = u.Cross(v);
        if (normal.Length <= 1e-12d)
        {
            diagnostic = "invalid-planar-rectangle-degenerate-normal";
            return false;
        }

        parameterization = new PlanarRectangleParameterization(bounded.Corner00, u, v);
        diagnostic = "ok";
        return true;
    }
}
