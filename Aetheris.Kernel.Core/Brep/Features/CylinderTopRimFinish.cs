using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static class CylinderTopRimFinish
{
    public static KernelResult<BrepBody> Build(double radius, double height, double setback, bool fillet)
    {
        const double tolerance = 1e-9;
        if (!double.IsFinite(radius) || !double.IsFinite(height) || !double.IsFinite(setback)
            || radius <= tolerance || height <= tolerance || setback <= tolerance || setback > radius || setback >= height - tolerance)
            return KernelResult<BrepBody>.Failure([new(KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error,
                "cylinder-rim-finish-distance-out-of-range: the setback must be positive, at most the radius, and smaller than the height.")]);

        var shoulder = height - setback;
        var capRadius = radius - setback;
        if (capRadius is > 0 and <= 1e-7)
            return KernelResult<BrepBody>.Failure([new(KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error,
                "cylinder-rim-finish-cap-below-tolerance: the remaining positive top radius is below the construction tolerance.")]);
        var spans = new List<PlanarSpan>
        {
            new PlanarLine((0, 0), (radius, 0)),
            new PlanarLine((radius, 0), (radius, shoulder)),
            fillet ? new PlanarArc((capRadius, shoulder), setback, 0, double.Pi / 2)
                : new PlanarLine((radius, shoulder), (capRadius, height)),
        };
        if (capRadius > 0) spans.Add(new PlanarLine((capRadius, height), (0, height)));
        spans.Add(new PlanarLine((0, height), (0, 0)));
        var built = BrepRevolvedShell.Build(spans, RevolutionFrame.WorldZ, allowBoundedRimLimits: true);
        return built.IsSuccess ? KernelResult<BrepBody>.Success(built.Value.Body) : KernelResult<BrepBody>.Failure(built.Diagnostics);
    }
}
