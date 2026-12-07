using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.Execution;

namespace Aetheris.Kernel.Firmament.Connectors;

/// <summary>
/// Library parts written in Firmament itself, built the way any document is. The cube with a cylindrical hole is a
/// 20 mm cube centred on the origin with a 6 mm hole through it along Z: a holed Box, so a Compose.
/// </summary>
internal static class FirmamentLibraryParts
{
    internal const string CubeWithCylindricalHolePartName = "cube_with_cylindrical_hole";

    private const string CubeWithCylindricalHoleSource = """
        Model cube_with_cylindrical_hole {
            units: mm
            Box Cube { size: [20mm, 20mm, 20mm] }
            Modify Cube { Hole<Shaft> Bore { on: +Z; center: [0mm, 0mm]; diameter: 6mm; end: ThroughAll } }
        }
        """;

    internal static KernelResult<BrepBody>? TryCreate(string partName)
    {
        if (partName != CubeWithCylindricalHolePartName) return null;
        var built = FirmamentBuildAndExport.CompileSource(CubeWithCylindricalHoleSource);
        if (!built.IsSuccess) return KernelResult<BrepBody>.Failure(built.Diagnostics);
        if (built.Value.RuntimeBody is not { } body)
            return KernelResult<BrepBody>.Failure([new KernelDiagnostic(KernelDiagnosticCode.InternalError, KernelDiagnosticSeverity.Error,
                $"Library part '{partName}' built without a body.")]);
        // A Box stands on Z = 0; the library part is centred.
        return KernelResult<BrepBody>.Success(FirmamentPrimitiveExecutionTranslation.TranslateBody(body, new Vector3D(0, 0, -10)));
    }
}
