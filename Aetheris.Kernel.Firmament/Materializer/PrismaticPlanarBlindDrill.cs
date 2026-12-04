using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record PrismaticPlanarBlindDrill(string Name, string DiagnosticName, ConstructionPlane Plane,
    (double X, double Y) Center, double Radius, double ShaftDepth, double PointAngle,
    BrepImportedEdgeFinish.BlindDrillStep? Counterbore)
{
    internal KernelResult<BrepBody> Apply(BrepBody body)
    {
        try
        {
            return KernelResult<BrepBody>.Success(BrepImportedEdgeFinish.DrillPlanarBlindHole(body,
                Plane.ToWorld(Center), Plane.AxisZ, Plane.AxisX, Radius, ShaftDepth, PointAngle, Counterbore));
        }
        catch (ArgumentException error)
        {
            return KernelResult<BrepBody>.Failure([
                new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                    $"{DiagnosticCode(Plane)}:{DiagnosticName}: {error.Message}", "FirmamentV2.ProfileComposition")]);
        }
    }

    /// <summary>Cut every drill in one splice. A refusal is reported against its own drill by cutting them one at a
    /// time.</summary>
    internal static KernelResult<BrepBody> ApplyAll(BrepBody body, IReadOnlyList<PrismaticPlanarBlindDrill> drills)
    {
        if (drills.Count == 0) return KernelResult<BrepBody>.Success(body);
        try
        {
            return KernelResult<BrepBody>.Success(BrepImportedEdgeFinish.DrillPlanarBlindHoles(body, drills.Select(drill =>
                new BrepImportedEdgeFinish.BlindDrill(drill.Plane.ToWorld(drill.Center), drill.Plane.AxisZ, drill.Plane.AxisX,
                    drill.Radius, drill.ShaftDepth, drill.PointAngle, drill.Counterbore)).ToArray()));
        }
        catch (ArgumentException)
        {
            foreach (var drill in drills)
            {
                var drilled = drill.Apply(body);
                if (!drilled.IsSuccess) return drilled;
                body = drilled.Value;
            }
            return KernelResult<BrepBody>.Success(body);
        }
    }

    internal AnalyticPatchStep Step() => new BrepImportedEdgeFinish.BlindDrillPatchStep(
        new(Plane.ToWorld(Center), Plane.AxisZ, Plane.AxisX, Radius, ShaftDepth, PointAngle, Counterbore));

    internal static string DiagnosticCode(ConstructionPlane plane) =>
        plane.AxisZ.Z > 1 - 1e-8 ? "compose-bottom-blind-drill" : "compose-inclined-blind-drill";
}
