using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class FirmamentInputProvenance
{
    internal static IEnumerable<string> References(ExpressionSyntax expression) =>
        References(FirmamentSyntaxTraversal.Expressions(expression));

    internal static IEnumerable<string> References(IEnumerable<ExpressionSyntax> expressions)
    {
        var names = expressions.Where(expression => expression is ReferenceSyntax or MemberSyntax)
            .Select(FirmamentSyntaxValues.Reference).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToArray();
        return names.Where(name => !names.Any(other => other.StartsWith(name + ".", StringComparison.Ordinal)));
    }

    internal static FirmamentV2ValidationDiagnostic Locate(FirmamentV2ValidationDiagnostic diagnostic,
        string identity, IReadOnlyList<FirmamentV2InputOrigin> inputs, FirmamentV2SourceSpan? fallback)
    {
        var span = inputs.FirstOrDefault(input => input.SourceSpan is not null && input.Kind is ("PatternRow" or "Override" or "Argument"))?.SourceSpan
            ?? inputs.FirstOrDefault(input => input.SourceSpan is not null)?.SourceSpan ?? fallback;
        return diagnostic with
        {
            ApplicationIdentity = identity,
            InputOrigins = inputs,
            SourceSpan = span,
            IsOriginalSource = span is not null,
            LocationNote = span is null ? diagnostic.LocationNote : null,
        };
    }

    internal static FirmamentV2ParseResult LocateFootprintErrors(FirmamentV2ParseResult result, FirmamentV2FeatureExpansion.Result expansion)
    {
        const string code = "firmament-feature-footprint-outside-span";
        var located = new List<FirmamentV2ValidationDiagnostic>();
        foreach (var message in result.Diagnostics.Where(message => message.StartsWith(code + ":", StringComparison.Ordinal)))
        {
            var parts = message.Split(':', 4);
            if (parts.Length < 3) continue;
            var matches = expansion.Invocations.Where(invocation => expansion.ResultInputs.ContainsKey(invocation.Ordinal)
                && (invocation.ResultIdentity == parts[1] || invocation.GeneratedResults.Contains(parts[1], StringComparer.Ordinal))).ToArray();
            if (matches is not [var invocation] || invocation.ApplicationIdentity is not { } identity) continue;
            var fields = expansion.ResultInputs[invocation.Ordinal];
            var names = new[] { "center", "diameter", "counterboreDiameter", "countersinkDiameter", "on", "profile" };
            var inputs = names.SelectMany(name => fields.GetValueOrDefault(name) ?? []).Distinct().ToArray();
            if (inputs.Length == 0) continue;
            var detail = parts.Length == 4 ? $" ({parts[3]})" : "";
            located.Add(Locate(new(code, "error", $"The footprint of '{invocation.GeneratedResults.FirstOrDefault() ?? parts[1]}' crosses support '{parts[2]}'{detail}.",
                Target: parts[1]) { Stage = "Feature footprint", ProducerCode = message }, identity, inputs,
                invocation.InvocationOrigin is { LocationNote: null } origin ? origin.SourceSpan : null));
        }
        return located.Count == 0 ? result : result with { SyntaxDiagnostics = [.. result.SyntaxDiagnostics, .. located] };
    }
}
