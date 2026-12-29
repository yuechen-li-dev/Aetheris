using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>A value a Template was given for one part: a length in mm, an angle in degrees, a number, or text.</summary>
public sealed record PartFamilyValue(string Name, string Type, double? Number, string? Text);

/// <summary>One named part of a Template, with a source that contains only that part.</summary>
public sealed record PartFamilyMember(string Name, string Template, string Source, IReadOnlyList<PartFamilyValue> Values);

/// <summary>
/// A file may name several parts of its Templates, as in <c>Model Bracket80 = Bracket&lt;width: 80mm&gt;</c>. Such a file is a
/// family. It is not one part, so only commands that take a family read it whole.
/// </summary>
public static class PartFamily
{
    public const string SeveralParts = "firmament-v2-several-parts";

    /// <summary>The parts a file names, in order; empty when the file is not made of Template parts alone.</summary>
    public static IReadOnlyList<PartFamilyMember> Read(string source)
    {
        var named = Named(source);
        return named.Select(part =>
        {
            // Blank the other parts instead of cutting them out, so that every remaining position stays where the author wrote it.
            var text = source.ToCharArray();
            foreach (var other in named.Where(o => o != part))
                for (var i = other.Span.Start; i < other.Span.Start + other.Span.Length; i++)
                    if (text[i] is not ('\r' or '\n')) text[i] = ' ';
            var alone = new string(text);
            var template = ((SpecializationSyntax)part.Initializer!).Target is ReferenceSyntax target ? target.Name.Text : "";
            return new PartFamilyMember(part.Name!.Text, template, alone, Values(alone, part.Name.Text));
        }).ToArray();
    }

    /// <summary>The source with other values for one named part of a Template. A value already given is replaced where it stands.</summary>
    public static string With(string source, string part, IReadOnlyDictionary<string, string> values)
    {
        var declaration = FirmamentSyntaxParser.Parse(source).Document.Statements.OfType<DeclarationSyntax>()
            .Single(d => d is { Type.Name.Text: "Model", Body: null, Initializer: SpecializationSyntax } && d.Name?.Text == part);
        var given = (SpecializationSyntax)declaration.Initializer!;
        var edits = new List<(int Start, int Length, string Text)>(); var added = new List<string>();
        foreach (var (name, text) in values)
            if (given.Arguments.FirstOrDefault(a => a.Name?.Text == name) is { } argument) edits.Add((argument.Value.Span.Start, argument.Value.Span.Length, text));
            else added.Add($"{name}: {text}");
        // Before the closing bracket of the list.
        if (added.Count > 0) edits.Add((given.Span.Start + given.Span.Length - 1, 0, (given.Arguments.Count > 0 ? ", " : "") + string.Join(", ", added)));
        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start)) source = source[..start] + text + source[(start + length)..];
        return source;
    }

    /// <summary>The error for a file that names several parts where one is wanted, or null.</summary>
    internal static string? Refusal(string source)
    {
        var named = Named(source);
        return named.Length < 2 ? null : $"{SeveralParts}: This file names {named.Length} parts: {string.Join(", ", named.Select(n => n.Name!.Text))}. "
            + "One part is needed here, so keep one of them. To send them all as the types of one family, use: aetheris exchange out revit.";
    }

    private static DeclarationSyntax[] Named(string source)
    {
        var parsed = FirmamentSyntaxParser.Parse(source);
        if (!parsed.IsSuccess) return [];
        var top = parsed.Document.Statements.OfType<DeclarationSyntax>().ToArray();
        // A part or an assembly written out beside them is what the file is about.
        if (top.Any(d => d.Type.Name.Text is "Model" or "Assembly" && d.Body is not null && d.Modifiers.Count == 0)) return [];
        return [.. top.Where(d => d is { Type.Name.Text: "Model", Body: null, Name: not null, Initializer: SpecializationSyntax })];
    }

    private static PartFamilyValue[] Values(string source, string instance)
    {
        var errors = new List<string>();
        var values = new FirmamentCompileTimeValues(source);
        if (FirmamentV2TemplateExpansion.Expand(source, errors, values)?.Instantiations.FirstOrDefault(i => i.Instance == instance) is not { } made) return [];
        var template = new FirmamentTemplateSyntax(source, errors).Declarations.FirstOrDefault(t => t.Name == made.Template);
        return [.. (template?.Parameters.OfType<TemplateValueParameterIr>() ?? []).Select(parameter =>
        {
            // A Record is several values and has no single one to show.
            if (!made.ValueArguments.TryGetValue(parameter.Name, out var written)) return null;
            var nominal = values.NominalExpression(written);
            if (!FirmamentNumericEvaluation.TryEvaluateScalar(nominal, out var number, out var unit)) return new PartFamilyValue(parameter.Name, parameter.TypeName, null, nominal.Trim('"'));
            return new PartFamilyValue(parameter.Name, parameter.TypeName, unit == "rad" ? number * 180 / Math.PI : number, null);
        }).OfType<PartFamilyValue>()];
    }
}
