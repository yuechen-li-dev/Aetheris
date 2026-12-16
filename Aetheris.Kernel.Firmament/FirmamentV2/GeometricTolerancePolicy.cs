using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public sealed record GeometricRequirement(string Name, string Kind, double Tolerance, string Source,
    IReadOnlyList<string> Targets, IReadOnlyList<string> DatumReferences, string? ZoneForm,
    IReadOnlyList<string> Modifiers, string? Policy, int? Edition, bool EditionPinned, string? Rule)
{
    public string? Provenance => Policy == null ? null : Policy + (Edition is null ? "" : $"@{Edition}") + "." + Rule;
    public string Applicability => Source == "General" ? "NominalGeometryChecked" : "Explicit";
}

// A policy supplies the zone width only. The author still owns the target,
// the zone shape, and the datum reference. No controls are inferred from a note.
internal sealed record GeometricTolerancePolicy(string Name, int? Edition, bool Pinned,
    IReadOnlyDictionary<string, double> Limits)
{
    private const string Code = "firmament-v2-pmi-general-geometry";
    internal const string NoteName = "TolerancePolicy";
    internal string Summary => Name + DimensionalTolerancePolicy.EditionSuffix(Edition, Pinned);

    internal static GeometricTolerancePolicy? Bind(ExpressionSyntax expression, ExpressionSyntax? requested,
        FirmamentCompileTimeValues values, List<string> errors)
    {
        if (expression is not ReferenceSyntax reference || !values.TryTableStruct(reference.Name.Text, out var instance))
        {
            errors.Add($"{Code}: Choose a named Concept Struct for geometry.");
            return null;
        }
        int? edition = null;
        var limits = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, authored) in instance.Scalars)
        {
            var value = values.NominalExpression(authored);
            if (key == "edition")
            {
                if (value is LiteralSyntax { Kind: LiteralKind.Number } n && int.TryParse(n.Raw, out var id) && id > 0)
                    edition = id;
                else errors.Add($"{Code}:{instance.Name}: Use a positive integer edition.");
                continue;
            }
            if (key is not ("flatness" or "parallelism" or "perpendicularity" or "cylindricity"))
                errors.Add($"{Code}:{instance.Name}.{key}: Use flatness, parallelism, perpendicularity or cylindricity.");
            else if (!FirmamentSyntaxValues.TryMeasure(value, "mm", out var mm) || !double.IsFinite(mm) || mm <= 0 ||
                values.TryValue(FirmamentSyntaxValues.Reference(authored) ?? "", out var input) && input.Tolerance != null)
                errors.Add($"{Code}:{instance.Name}.{key}: Supply a positive untoleranced Length for the total zone width.");
            else limits.Add(key, mm);
        }
        if (limits.Count == 0 || instance.Tables.Count != 0)
            errors.Add($"{Code}:{instance.Name}: Specify fixed geometric zone widths in mm. Size bands apply to dimensional policies.");
        if (requested != null && (values.NominalExpression(requested) is not LiteralSyntax { Kind: LiteralKind.Number } pin ||
            !int.TryParse(pin.Raw, out var wanted) || wanted != edition))
            errors.Add($"{Code}:{instance.Name}: geometryEdition must match {edition?.ToString() ?? "a declared edition"}. Omit it to follow the current definition.");
        return new(instance.Name, edition, requested != null, limits);
    }

    internal static FirmamentV2Document Resolve(FirmamentV2Document document, DimensionalTolerancePolicy? dimensions,
        GeometricTolerancePolicy? geometry, List<string> errors)
    {
        if (document.BoundPmi is not { } block)
        {
            errors.Add($"{Code}: GeneralTolerance needs a bound Pmi block.");
            return document;
        }
        var resolved = new Dictionary<string, double>(StringComparer.Ordinal);
        var controls = block.Controls.Select(control =>
        {
            if (!control.UsesGeneralTolerance) return control;
            var kind = Step242GeometricToleranceKinds.Find(control.Kind.ToString())!.Name;
            var rule = kind.ToLowerInvariant();
            void Error(string reason) => errors.Add($"{Code}: {control.Name} ({kind}). {reason}");
            if (geometry == null || !geometry.Limits.TryGetValue(rule, out var mm))
            {
                Error($"No general {rule} limit applies. Supply an individual tolerance or select a geometry policy with this rule.");
                return control;
            }
            if (control.Targets.Count != 1 || control.Modifiers.Count != 0)
                Error("Use one target without modifiers or give this control an individual tolerance.");
            if (kind is "Parallelism" or "Perpendicularity" && control.DatumRefs.Count != 1)
                Error("Select one planar datum or give the full datum frame an individual tolerance.");
            resolved[control.Name] = mm;
            return control with { ControlTolerance = new(FirmamentV2PrimitiveType.Length, mm, mm, "mm",
                FormattableString.Invariant($"{mm:R}mm")) };
        }).ToArray();
        var bound = block with { GeneralTolerance = dimensions, GeometryPolicy = geometry, Controls = controls };
        if (bound.PolicyNote != null && document.Pmi?.Any(p => p.Name == NoteName) == true)
            errors.Add($"{Code}: Rename '{NoteName}'. That name identifies the generated policy annotation.");
        return document with { BoundPmi = bound,
            Pmi = document.Pmi?.Select(p => resolved.TryGetValue(p.Name, out var mm) ? p with { Value = mm } : p).ToArray() };
    }

    internal static GeometricRequirement[] Describe(FirmamentV2BoundPmiBlock? block)
    {
        if (block == null) return [];
        return block.Controls.Where(c => c.ControlTolerance != null).Select(c =>
        {
            var policy = c.UsesGeneralTolerance ? block.GeometryPolicy : null;
            var kind = Step242GeometricToleranceKinds.Find(c.Kind.ToString())?.Name ?? c.Kind.ToString();
            return new GeometricRequirement(c.Name, kind, c.ControlTolerance!.NumericValue!.Value,
                policy == null ? "Explicit" : "General", c.Targets, c.DatumRefs, c.ZoneForm, c.Modifiers,
                policy?.Name, policy?.Edition, policy?.Pinned == true, policy == null ? null : kind.ToLowerInvariant());
        }).ToArray();
    }
}
