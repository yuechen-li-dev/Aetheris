using System.Text;

namespace Aetheris.Kernel.Core.Brep.Interchange;

public sealed record UsdaLayer(Dictionary<string, object?> Metadata, List<UsdaPrim> Prims);

public sealed record UsdaPrim(string Specifier, string? Type, string Name, List<UsdaAttribute> Attributes, List<UsdaPrim> Children);

public sealed record UsdaAttribute(string Type, string Name, object? Value);

/// <summary>A number keeps its source text so ints and doubles parse exactly.</summary>
public sealed record UsdaNumber(string Text);

/// <summary>
/// A tolerant reader for the USDA subset that layers written by Aetheris and
/// re-saved by other tools contain: layer metadata, prims, attributes and their
/// values. Values are strings, <see cref="UsdaNumber"/>, identifiers (as
/// strings), lists, tuples (lists) and dictionaries. Relationships, connections,
/// time samples and variant sets are read past without being modelled.
/// </summary>
public static class UsdaParser
{
    public static UsdaLayer Parse(string text)
    {
        var p = new Cursor(Tokenize(text));
        var metadata = p.Peek("(") ? Metadata(p) : new Dictionary<string, object?>(StringComparer.Ordinal);
        var prims = new List<UsdaPrim>();
        while (!p.AtEnd) prims.Add(Prim(p));
        return new UsdaLayer(metadata, prims);
    }

    private static UsdaPrim Prim(Cursor p)
    {
        var specifier = p.Ident();
        if (specifier is not ("def" or "over" or "class")) throw p.Error($"expected def, over or class, found '{specifier}'");
        string? type = p.Next.Kind == Kind.Ident ? p.Ident() : null;
        var name = p.String();
        if (p.Peek("(")) Metadata(p);
        p.Expect("{");
        var attributes = new List<UsdaAttribute>();
        var children = new List<UsdaPrim>();
        while (!p.Peek("}"))
        {
            if (p.Next is { Kind: Kind.Ident, Text: "def" or "over" or "class" }) { children.Add(Prim(p)); continue; }
            if (p.Next is { Kind: Kind.Ident, Text: "variantSet" or "reorder" }) { SkipStatement(p); continue; }
            Property(p, attributes);
        }
        p.Expect("}");
        return new UsdaPrim(specifier, type, name, attributes, children);
    }

    private static void Property(Cursor p, List<UsdaAttribute> attributes)
    {
        var words = new List<string>();
        while (p.Next is { Kind: Kind.Ident, Text: "custom" or "uniform" or "varying" or "prepend" or "append" or "add" or "delete" }) words.Add(p.Ident());
        var type = p.Ident();
        if (type == "rel") { p.Ident(); SkipToPropertyEnd(p); return; }
        if (p.Peek("[")) { p.Expect("["); p.Expect("]"); type += "[]"; }
        var name = p.Ident();
        object? value = null;
        if (name.EndsWith(".connect", StringComparison.Ordinal) || name.EndsWith(".timeSamples", StringComparison.Ordinal)) { SkipToPropertyEnd(p); return; }
        if (p.Peek("=")) { p.Expect("="); value = Value(p); }
        if (p.Peek("(")) Metadata(p);
        attributes.Add(new UsdaAttribute(type, name, value));
    }

    private static Dictionary<string, object?> Metadata(Cursor p)
    {
        var entries = new Dictionary<string, object?>(StringComparer.Ordinal);
        p.Expect("(");
        while (!p.Peek(")"))
        {
            if (p.Next.Kind == Kind.String) { entries["doc"] = p.String(); continue; }
            var key = p.Ident();
            if (key is "prepend" or "append" or "add" or "delete" or "reorder") key = p.Ident();
            object? value = null;
            if (p.Peek("=")) { p.Expect("="); value = Value(p); }
            entries[key] = value;
            if (p.Peek(";")) p.Expect(";");
        }
        p.Expect(")");
        return entries;
    }

    private static object? Value(Cursor p)
    {
        var token = p.Next;
        switch (token.Kind)
        {
            case Kind.String: return p.String();
            case Kind.Number: p.Advance(); return new UsdaNumber(token.Text);
            case Kind.Ident: p.Advance(); return token.Text;
            case Kind.Asset: case Kind.Path: p.Advance(); return token.Text;
        }
        if (p.Peek("[")) return List(p, "[", "]");
        if (p.Peek("(")) return List(p, "(", ")");
        if (p.Peek("{")) return Dictionary(p);
        throw p.Error($"unexpected '{token.Text}'");
    }

    private static List<object?> List(Cursor p, string open, string close)
    {
        var items = new List<object?>();
        p.Expect(open);
        while (!p.Peek(close))
        {
            items.Add(Value(p));
            if (!p.Peek(close)) p.Expect(",");
        }
        p.Expect(close);
        return items;
    }

    private static Dictionary<string, object?> Dictionary(Cursor p)
    {
        var entries = new Dictionary<string, object?>(StringComparer.Ordinal);
        p.Expect("{");
        while (!p.Peek("}"))
        {
            p.Ident();                                      // value type, e.g. string or dictionary
            if (p.Peek("[")) { p.Expect("["); p.Expect("]"); }
            var key = p.Next.Kind == Kind.String ? p.String() : p.Ident();
            p.Expect("=");
            entries[key] = Value(p);
            if (p.Peek(";") || p.Peek(",")) p.Advance();
        }
        p.Expect("}");
        return entries;
    }

    private static void SkipStatement(Cursor p)
    {
        while (!p.AtEnd && !p.Peek("{") && !p.Peek("}")) p.Advance();
        if (p.Peek("{")) SkipBalanced(p);
    }

    private static void SkipToPropertyEnd(Cursor p)
    {
        if (p.Peek("=")) { p.Expect("="); if (p.Peek("{") || p.Peek("[") || p.Peek("(")) SkipBalanced(p); else p.Advance(); }
        if (p.Peek("(")) SkipBalanced(p);
    }

    private static void SkipBalanced(Cursor p)
    {
        var depth = 0;
        do
        {
            if (p.Peek("{") || p.Peek("[") || p.Peek("(")) depth++;
            else if (p.Peek("}") || p.Peek("]") || p.Peek(")")) depth--;
            p.Advance();
        } while (depth > 0 && !p.AtEnd);
    }

    private enum Kind { Ident, String, Number, Punct, Asset, Path }

    private readonly record struct Token(Kind Kind, string Text, int Line);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = text.IndexOf('\n') is var first and >= 0 ? first + 1 : text.Length;   // the #usda header line
        var line = 2;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '#') { while (i < text.Length && text[i] != '\n') i++; continue; }
            if (c is '"' or '\'')
            {
                var triple = i + 2 < text.Length && text[i + 1] == c && text[i + 2] == c;
                var value = new StringBuilder();
                i += triple ? 3 : 1;
                while (true)
                {
                    if (i >= text.Length) throw new InvalidDataException($"usda-parse: unterminated string at line {line}.");
                    if (triple ? i + 2 < text.Length && text[i] == c && text[i + 1] == c && text[i + 2] == c : text[i] == c) { i += triple ? 3 : 1; break; }
                    if (text[i] == '\n') { if (!triple) throw new InvalidDataException($"usda-parse: newline in string at line {line}."); line++; }
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        var e = text[i + 1];
                        value.Append(e switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => e });
                        i += 2;
                        continue;
                    }
                    value.Append(text[i++]);
                }
                tokens.Add(new Token(Kind.String, value.ToString(), line));
                continue;
            }
            if (c == '@')
            {
                var end = text.IndexOf('@', i + 1);
                if (end < 0) throw new InvalidDataException($"usda-parse: unterminated asset path at line {line}.");
                tokens.Add(new Token(Kind.Asset, text[(i + 1)..end], line)); i = end + 1; continue;
            }
            if (c == '<')
            {
                var end = text.IndexOf('>', i + 1);
                if (end < 0) throw new InvalidDataException($"usda-parse: unterminated path at line {line}.");
                tokens.Add(new Token(Kind.Path, text[(i + 1)..end], line)); i = end + 1; continue;
            }
            if (char.IsDigit(c) || ((c is '-' or '+' or '.') && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || text[i + 1] == '.')))
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '.' or '-' or '+')) i++;
                tokens.Add(new Token(Kind.Number, text[start..i], line));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or ':' or '.')) i++;
                tokens.Add(new Token(Kind.Ident, text[start..i], line));
                continue;
            }
            if ("()[]{}=,;:".Contains(c)) { tokens.Add(new Token(Kind.Punct, c.ToString(), line)); i++; continue; }
            throw new InvalidDataException($"usda-parse: unexpected '{c}' at line {line}.");
        }
        return tokens;
    }

    private sealed class Cursor(List<Token> tokens)
    {
        private int index;
        public bool AtEnd => index >= tokens.Count;
        public Token Next => AtEnd ? new Token(Kind.Punct, "<end>", tokens.Count == 0 ? 0 : tokens[^1].Line) : tokens[index];
        public bool Peek(string punct) => !AtEnd && tokens[index] is { Kind: Kind.Punct } t && t.Text == punct;
        public void Advance() => index++;
        public void Expect(string punct) { if (!Peek(punct)) throw Error($"expected '{punct}', found '{Next.Text}'"); index++; }
        public string Ident() => Next.Kind == Kind.Ident ? tokens[index++].Text : throw Error($"expected a name, found '{Next.Text}'");
        public string String() => Next.Kind == Kind.String ? tokens[index++].Text : throw Error($"expected a string, found '{Next.Text}'");
        public InvalidDataException Error(string message) => new($"usda-parse: {message} at line {Next.Line}.");
    }
}
