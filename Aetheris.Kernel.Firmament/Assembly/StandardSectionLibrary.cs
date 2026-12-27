using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary><c>Use Standard.Sections;</c>: tubes, angles and bars to place along a line. <c>Use Standard.Piping;</c>: pipe runs along a path.</summary>
public static class StandardSectionLibrary
{
    private static readonly (string Module, Lazy<string> Text)[] Libraries = [("Standard.Sections", Load("StandardSections")), ("Standard.Piping", Load("StandardPiping"))];

    private static Lazy<string> Load(string file) => new(() =>
    {
        using var stream = typeof(StandardSectionLibrary).Assembly.GetManifestResourceStream($"Aetheris.Standard.{file}.firmament")
            ?? throw new InvalidOperationException($"The embedded library '{file}' was not found.");
        using var reader = new StreamReader(stream);
        return FirmamentV2.FirmamentSourceSpelling.Normalize(reader.ReadToEnd());
    });

    /// <summary>
    /// The document with the libraries that it uses after it, so nothing the author wrote moves. A declaration of the author's own by
    /// the same name stands, and the library's is left out.
    /// </summary>
    internal static string Resolve(string source)
    {
        if (!Libraries.Any(l => source.Contains(l.Module, StringComparison.Ordinal))) return source;
        var document = FirmamentSyntaxParser.Parse(source).Document; var text = source.ToCharArray(); var added = "";
        var own = document.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text is "Struct" or "Record" or "Static").Select(d => d.Name?.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var (module, library) in Libraries)
        {
            var uses = document.Statements.OfType<DirectiveSyntax>().Where(d => d.Kind == DirectiveKind.Use && FirmamentSyntaxValues.Reference(d.Value) == module).ToArray();
            if (uses.Length == 0) continue;
            foreach (var use in uses)
            {
                var end = use.Span.Start + use.Span.Length;
                Array.Fill(text, ' ', use.Span.Start, use.Span.Length);
                if (end < text.Length && text[end] == ';') text[end] = ' ';
            }
            added += "\n" + string.Join("\n", FirmamentSyntaxParser.Parse(library.Value).Document.Statements.OfType<DeclarationSyntax>()
                .Where(d => !own.Contains(d.Name?.Text)).Select(d => library.Value.Substring(d.Span.Start, d.Span.Length)));
        }
        return added.Length == 0 ? source : new string(text) + added;
    }
}
