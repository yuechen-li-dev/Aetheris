using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary><c>Use Standard.Sections;</c>: tubes, angles and bars to place along a line. <c>Use Standard.Piping;</c>: pipe runs along a path.
/// <c>Use Standard.Fasteners;</c> and <c>Use Standard.Flanges;</c>: what holds parts together.</summary>
public static class StandardSectionLibrary
{
    private static readonly (string Module, Lazy<string> Text)[] Libraries = 
        [("Standard.Sections", Load("StandardSections")), ("Standard.Piping", Load("StandardPiping")), ("Standard.Fasteners", Load("StandardFasteners")), ("Standard.Flanges", Load("StandardFlanges"))];
    /// <summary>What a library is itself made with.</summary>
    private static readonly Dictionary<string, string[]> Needs = new(StringComparer.Ordinal) { ["Standard.Flanges"] = ["Standard.Piping", "Standard.Fasteners"] };

    private static Lazy<string> Load(string file) => new(() =>
    {
        using var stream = typeof(StandardSectionLibrary).Assembly.GetManifestResourceStream($"Aetheris.Standard.{file}.firmament")
            ?? throw new InvalidOperationException($"The embedded library '{file}' was not found.");
        using var reader = new StreamReader(stream);
        return FirmamentV2.FirmamentSourceSpelling.Normalize(reader.ReadToEnd());
    });

    /// <summary>Whether it uses a library that has Subassemblies.</summary>
    internal static bool HasUnits(string source) => Libraries.Any(l => source.Contains(l.Module, StringComparison.Ordinal) && l.Text.Value.Contains("Subassembly ", StringComparison.Ordinal))
        && FirmamentSyntaxParser.Parse(source).Document.Statements.OfType<DirectiveSyntax>().Any(d => d.Kind == DirectiveKind.Use
            && FirmamentSyntaxValues.Reference(d.Value) is { } used && Libraries.Any(l => l.Module == used && l.Text.Value.Contains("Subassembly ", StringComparison.Ordinal)));

    /// <summary>
    /// The document with the libraries that it uses after it, so nothing the author wrote moves. A declaration of the author's own by
    /// the same name stands, and the library's is left out.
    /// </summary>
    internal static string Resolve(string source)
    {
        if (!Libraries.Any(l => source.Contains(l.Module, StringComparison.Ordinal))) return source;
        var document = FirmamentSyntaxParser.Parse(source).Document; var text = source.ToCharArray(); var added = "";
        var own = document.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text is "Struct" or "Record" or "Static" or "Subassembly" or "Interface" or "Material" or "Appearance").Select(d => d.Name?.Text).ToHashSet(StringComparer.Ordinal);
        var used = document.Statements.OfType<DirectiveSyntax>().Where(d => d.Kind == DirectiveKind.Use).Select(d => FirmamentSyntaxValues.Reference(d.Value) ?? "").ToHashSet(StringComparer.Ordinal);
        used.UnionWith(used.SelectMany(u => Needs.GetValueOrDefault(u, [])).ToArray());
        foreach (var (module, library) in Libraries)
        {
            var uses = document.Statements.OfType<DirectiveSyntax>().Where(d => d.Kind == DirectiveKind.Use && FirmamentSyntaxValues.Reference(d.Value) == module).ToArray();
            if (!used.Contains(module)) continue;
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
