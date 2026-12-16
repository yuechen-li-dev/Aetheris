using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record FirmamentGeometryAssertion(string Id, string Kind, string TargetBodyId,
    double[]? Minimum, double[]? Maximum, double ToleranceMm, IReadOnlyDictionary<string, int>? Counts,
    string? Note, FirmamentV2SourceSpan SourceSpan)
{
    public IReadOnlyDictionary<string, double[]>? HoleChecks { get; init; }
}
public sealed record FirmamentGeometryAssertionResult(string AssertionId, string Kind, string TargetBodyId,
    bool Passed, string MeasurementMethod, string? Diagnostic, FirmamentV2SourceSpan SourceSpan);

internal static class FirmamentAssertionSyntax
{
    internal static bool IsAssertion(DeclarationSyntax declaration) =>
        declaration.Modifiers.Any(m => IsAssertionModifier(m.Name.Text));

    internal static bool IsAssertionModifier(string text) => text is "Assert" or "Assert.Near";

    internal static bool IsNear(DeclarationSyntax declaration) =>
        declaration.Modifiers.Any(m => m.Name.Text == "Assert.Near");

    internal static IReadOnlyList<DeclarationSyntax> Declarations(string source) =>
        FirmamentV2Parser.MechanicalDeclarations(FirmamentSyntaxParser.Parse(source).Document.Statements)
            .Where(IsAssertion).ToArray();

    internal static (IReadOnlyList<FirmamentV2VolumeAssertion> Volume, IReadOnlyList<FirmamentGeometryAssertion> Geometry, IReadOnlyList<PartStackup> Stacks) Parse(
        string source, List<string> diagnostics, FirmamentCompileTimeValues compileTime)
    {
        var volume = new List<FirmamentV2VolumeAssertion>();
        var geometry = new List<FirmamentGeometryAssertion>();
        var stacks = new List<PartStackup>();
        foreach (var declaration in Declarations(source))
        {
            var kind = declaration.Type.Name.Text;
            var target = declaration.Name?.Text ?? "";
            var near = IsNear(declaration);
            if (near && kind is not ("Volume" or "Bounds" or "Hole"))
            {
                diagnostics.Add($"firmament-v2-assert-near-kind-unsupported:{kind}:{target}: Assert.Near admits Volume, Bounds and Hole.");
                continue;
            }
            if (kind is not ("Volume" or "Bounds" or "Topology" or "ToleranceStackup") && !(near && kind == "Hole"))
            { diagnostics.Add($"{FirmamentV2Parser.AssertVolumeKindUnsupported}:{kind}:{target}"); continue; }
            if (declaration.Body is null || target.Length == 0)
            { diagnostics.Add($"{FirmamentV2Parser.AssertVolumeMalformed}:{target}"); continue; }
            if (kind == "ToleranceStackup")
            {
                PartStackup.Bind(declaration, compileTime, stacks, diagnostics);
                continue;
            }
            // Hole expectations may track a design parameter independently of the feature.
            // Bind the same typed scalar expressions used to place the hole.
            var fields = new FirmamentSyntaxFields(declaration, diagnostics,
                bind: kind == "Hole" ? compileTime.NominalExpression : null);
            var noteExpression = fields.Take("Note");
            var note = noteExpression is LiteralSyntax { Kind: LiteralKind.String } ? FirmamentSyntaxValues.Reference(noteExpression) : null;
            if (noteExpression is not null && note is null) diagnostics.Add($"{FirmamentV2Parser.AssertVolumeMalformed}:{target}:Note");
            var id = kind.ToLowerInvariant() + ":" + target + ":" + declaration.Span.Start;
            if (kind == "Volume")
            {
                var expectedOk = Volume(fields.Take("Expected"), source, out var expected);
                var toleranceOk = Volume(fields.Take("Tolerance"), source, out var tolerance);
                if (!expectedOk) diagnostics.Add($"{FirmamentV2Parser.AssertVolumeExpectedDimensionMismatch}:{target}:Volume");
                if (!toleranceOk) diagnostics.Add($"{FirmamentV2Parser.AssertVolumeToleranceDimensionMismatch}:{target}:Volume");
                if (tolerance < 0) diagnostics.Add($"{FirmamentV2Parser.AssertVolumeToleranceNegative}:{target}");
                if (near && toleranceOk && tolerance == 0) diagnostics.Add(NearTolerance(target));
                if (expected < 0) diagnostics.Add($"{FirmamentV2Parser.AssertVolumeMalformed}:{target}:negative-expected");
                if (expectedOk && toleranceOk && expected >= 0 && (near ? tolerance > 0 : tolerance >= 0))
                    volume.Add(new(id, target, expected, tolerance, note, declaration.Span));
            }
            else if (kind == "Hole")
            {
                var tolerance = fields.Number("Tolerance", "mm");
                var checks = new Dictionary<string, double[]>(StringComparer.Ordinal);
                if (!double.IsFinite(tolerance) || tolerance <= 0) diagnostics.Add(NearTolerance(target));
                foreach (var field in new[] { "Center", "Entry", "Exit" })
                {
                    if (fields.Take(field) is not { } expression) continue;
                    var size = field == "Center" ? 2 : 3;
                    if (FirmamentSyntaxValues.Vector(expression, "mm", out var values) && values.Length == size && values.All(double.IsFinite))
                        checks.Add(field, values);
                    else diagnostics.Add($"firmament-v2-assert-hole-malformed:{target}:{field}: expected {size} coordinates in mm.");
                }
                foreach (var field in new[] { "Diameter", "Depth", "CounterboreDiameter", "CounterboreDepth", "CountersinkDiameter", "CountersinkDepth" })
                {
                    if (fields.Take(field) is not { } expression) continue;
                    if (FirmamentSyntaxValues.TryMeasure(expression, "mm", out var value) && double.IsFinite(value) && value > 0)
                        checks.Add(field, [value]);
                    else diagnostics.Add($"firmament-v2-assert-hole-malformed:{target}:{field}: expected a positive length in mm.");
                }
                if (checks.Count == 0) diagnostics.Add($"firmament-v2-assert-hole-malformed:{target}: specify a centre, entry, exit, diameter or depth.");
                else geometry.Add(new(id, kind, target, null, null, tolerance, null, note, declaration.Span) { HoleChecks = checks });
            }
            else if (kind == "Bounds")
            {
                var minimum = fields.Take("Min"); var maximum = fields.Take("Max");
                var tolerance = near ? fields.Number("Tolerance", "mm") : fields.Number("Tolerance", "mm", 0);
                if (near && tolerance == 0) diagnostics.Add(NearTolerance(target));
                var valid = FirmamentSyntaxValues.Vector(minimum, "mm", out var min) && min.Length == 3;
                valid &= FirmamentSyntaxValues.Vector(maximum, "mm", out var max) && max.Length == 3;
                valid &= double.IsFinite(tolerance) && tolerance >= 0;
                if (valid && Enumerable.Range(0, 3).Any(i => min[i] > max[i])) valid = false;
                if (!valid) diagnostics.Add($"firmament-v2-assert-bounds-malformed:{target}:expected-Min-Max-length-vectors-and-nonnegative-Tolerance");
                else if (!near || tolerance > 0) geometry.Add(new(id, kind, target, min, max, tolerance, null, note, declaration.Span));
            }
            else
            {
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var name in new[] { "Faces", "Edges", "Vertices", "Shells" })
                {
                    var value = fields.Take(name); if (value is null) continue;
                    if (!FirmamentSyntaxValues.TryMeasure(value, "", out var number) || !double.IsFinite(number) || number < 0 || number > int.MaxValue || Math.Truncate(number) != number)
                        diagnostics.Add($"firmament-v2-assert-topology-malformed:{target}:{name}:expected-nonnegative-integer");
                    else counts.Add(name, (int)number);
                }
                if (counts.Count == 0) diagnostics.Add($"firmament-v2-assert-topology-malformed:{target}:specify-at-least-one-count");
                else geometry.Add(new(id, kind, target, null, null, 0, counts, note, declaration.Span));
            }
            fields.Complete();
        }
        return (volume, geometry, stacks);
    }

    private static string NearTolerance(string target) =>
        $"firmament-v2-assert-near-tolerance-invalid:{target}: Assert.Near requires an explicit positive tolerance.";

    private static bool Volume(ExpressionSyntax? expression, string source, out double value)
    {
        value = double.NaN;
        if (expression is null) return false;
        var raw = source.Substring(expression.Span.Start, expression.Span.Length).Trim();
        return raw.EndsWith("mm^3", StringComparison.Ordinal)
            && double.TryParse(raw[..^4].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    internal static string Mask(string source)
    {
        var chars = source.ToCharArray();
        foreach (var declaration in Declarations(source))
            for (var i = declaration.Span.Start; i < declaration.Span.Start + declaration.Span.Length; i++)
                if (chars[i] is not ('\n' or '\r')) chars[i] = ' ';
        return new(chars);
    }
}
