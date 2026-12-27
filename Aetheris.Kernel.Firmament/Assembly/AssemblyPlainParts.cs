using System.Text.RegularExpressions;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>A Struct without parameters is a part like any other: <c>&lt;Part Lid = Cover&gt;</c>. Inside, it is a Template that takes nothing.</summary>
internal static class AssemblyPlainParts
{
    /// <param name="module">The whole text that this was taken from, when it was. Its parts are built from there.</param>
    internal static string Lower(string source, Func<string, bool> elsewhere, string? module)
    {
        if (!source.Contains("<Part", StringComparison.Ordinal)) return source;
        var used = Regex.Matches(source, @"<Part\s+\w+\s*=\s*(?<part>[A-Za-z_]\w*)\s*>", RegexOptions.CultureInvariant); if (used.Count == 0) return source;
        var parts = Plain(source).Where(d => !elsewhere(d.Name!.Text)).ToDictionary(d => d.Name!.Text, StringComparer.Ordinal);
        var apart = module is null ? [] : Plain(module).Select(d => d.Name!.Text).Where(n => !elsewhere(n)).ToHashSet(StringComparer.Ordinal);
        var named = used.Select(m => m.Groups["part"]).Where(g => parts.ContainsKey(g.Value) || apart.Contains(g.Value)).ToArray(); if (named.Length == 0) return source;
        foreach (var (at, text) in named.Select(g => (g.Index + g.Length, "<>")).Concat(named.Select(g => g.Value).Distinct(StringComparer.Ordinal).Where(parts.ContainsKey).Select(n => (parts[n].Span.Start, "Template<> "))).OrderByDescending(e => e.Item1))
            source = source.Insert(at, text);
        return source;
    }

    /// <summary>The text of a module that a part <c>Name&lt;&gt;</c> is built from.</summary>
    internal static string For(string identity, string source) => !identity.EndsWith("<>", StringComparison.Ordinal) || Plain(source).FirstOrDefault(d => d.Name!.Text == identity[..^2]) is not { } part ? source : source.Insert(part.Span.Start, "Template<> ");

    private static IEnumerable<DeclarationSyntax> Plain(string source) => FirmamentSyntaxParser.Parse(source).Document.Statements.OfType<DeclarationSyntax>()
        .Where(d => d is { Type.Name.Text: "Struct", Name: not null, Body: not null, Annotation: null } && d.Modifiers.Count == 0).DistinctBy(d => d.Name!.Text);
}
