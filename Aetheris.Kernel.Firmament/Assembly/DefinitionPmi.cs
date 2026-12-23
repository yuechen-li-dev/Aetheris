using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// The semantic annotations of one foreign part, taken from the STEP text its body was read from. They stay on that
/// part's product and are not assembly requirements. Two parts may each have a datum A.
/// </summary>
internal static class DefinitionPmi
{
    // Most parts have no annotations. This only avoids parsing their text again; the transfer decides.
    private static readonly string[] Signs =
        ["TOLERANCE", "DIMENSIONAL_", "DATUM", "ANGULAR_", "ANNOTATION_", "'note:", "'diameter:", "'dimension:", "firmament-geometric-target:"];

    /// <summary>Null when the part has no annotations. Fails when it has some that cannot be carried whole.</summary>
    internal static KernelResult<Step242PmiTransfer?> Read(string stepText, BrepBody body)
    {
        if (!Signs.Any(sign => stepText.Contains(sign, StringComparison.Ordinal))) return KernelResult<Step242PmiTransfer?>.Success(null);
        var transfer = Step242PmiTransfer.Read(stepText, body);
        return !transfer.IsSuccess ? KernelResult<Step242PmiTransfer?>.Failure(transfer.Diagnostics)
            : KernelResult<Step242PmiTransfer?>.Success(transfer.Value.SemanticRecordCount == 0 ? null : transfer.Value);
    }
}
