using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.StandardLibrary;

public static class StandardLibraryReusableParts
{
    public const string HexBoltPartName = "HexBolt";

    public static KernelResult<StandardLibraryPartDefinition> TryCreate(
        string partName,
        IReadOnlyDictionary<string, string> parameters,
        bool deferMakerMarkToCompiler = false)
    {
        if (!string.Equals(partName, HexBoltPartName, StringComparison.Ordinal))
            return KernelResult<StandardLibraryPartDefinition>.Failure([new KernelDiagnostic(
                KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error,
                $"StandardLibrary part '{partName}' was not found.")]);

        var parsed = HexBoltParameterBinding.Bind(parameters);
        if (!parsed.IsSuccess) return KernelResult<StandardLibraryPartDefinition>.Failure(parsed.Diagnostics);
        if (parameters.ContainsKey("MakerMark") && !deferMakerMarkToCompiler)
            return KernelResult<StandardLibraryPartDefinition>.Failure([new KernelDiagnostic(
                KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error,
                "HexBolt MakerMark requires the standalone Firmament part compiler; reusable assembly engraving is not yet supported.")]);
        var bodyStableId = parameters.TryGetValue("StableId", out var authoredId) && !string.IsNullOrWhiteSpace(authoredId)
            ? HexBoltParameterBinding.Text(authoredId)
            : "HexBolt";
        var bolt = HexBoltBuilder.Create(parsed.Value, bodyStableId);
        return bolt.IsSuccess
            ? KernelResult<StandardLibraryPartDefinition>.Success(new(bolt.Value.Body, bolt.Value))
            : KernelResult<StandardLibraryPartDefinition>.Failure(bolt.Diagnostics);
    }
}

public sealed record StandardLibraryPartDefinition(BrepBody Body, HexBoltDefinition? HexBolt);
