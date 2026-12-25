using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary><c>Use Standard.Sections;</c>: tubes, angles and bars to place along a line.</summary>
public static class StandardSectionLibrary
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = typeof(StandardSectionLibrary).Assembly.GetManifestResourceStream("Aetheris.Standard.StandardSections.firmament")
            ?? throw new InvalidOperationException("The embedded section library was not found.");
        using var reader = new StreamReader(stream);
        return FirmamentV2.FirmamentSourceSpelling.Normalize(reader.ReadToEnd());
    });

    public static string Source => Text.Value;

    /// <summary>
    /// The document with the sections after it, so nothing the author wrote moves. A Struct of the author's own by the same
    /// name stands, and the library's is left out.
    /// </summary>
    internal static string Resolve(string source)
    {
        if (!source.Contains("Standard.Sections", StringComparison.Ordinal)) return source;
        var document = FirmamentSyntaxParser.Parse(source).Document;
        var uses = document.Statements.OfType<DirectiveSyntax>().Where(d => d.Kind == DirectiveKind.Use && FirmamentSyntaxValues.Reference(d.Value) == "Standard.Sections").ToArray();
        if (uses.Length == 0) return source;
        var text = source.ToCharArray();
        foreach (var use in uses)
        {
            var end = use.Span.Start + use.Span.Length;
            Array.Fill(text, ' ', use.Span.Start, use.Span.Length);
            if (end < text.Length && text[end] == ';') text[end] = ' ';
        }
        var own = document.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Struct").Select(d => d.Name?.Text).ToHashSet(StringComparer.Ordinal);
        return new string(text) + "\n" + string.Join("\n", FirmamentSyntaxParser.Parse(Source).Document.Statements.OfType<DeclarationSyntax>()
            .Where(d => !own.Contains(d.Name?.Text)).Select(d => Source.Substring(d.Span.Start, d.Span.Length)));
    }
}
