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
    /// <param name="keepValue">Which attribute values to build. Others are read past without
    /// allocating, so a caller that needs a few attributes of a large layer stays fast.</param>
    public static UsdaLayer Parse(string text, Func<string, bool>? keepValue = null)
    {
        var p = new Cursor(text, keepValue);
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
            var word = p.Next.Kind == Kind.Ident ? p.TextOf(p.Next) : null;
            if (word is "def" or "over" or "class") { children.Add(Prim(p)); continue; }
            if (word is "variantSet" or "reorder") { SkipStatement(p); continue; }
            Property(p, attributes);
        }
        p.Expect("}");
        return new UsdaPrim(specifier, type, name, attributes, children);
    }

    private static void Property(Cursor p, List<UsdaAttribute> attributes)
    {
        var words = new List<string>();
        while (p.Next.Kind == Kind.Ident && p.TextOf(p.Next) is "custom" or "uniform" or "varying" or "prepend" or "append" or "add" or "delete") words.Add(p.Ident());
        var type = p.Ident();
        if (type == "rel") { p.Ident(); SkipToPropertyEnd(p); return; }
        if (p.Peek("[")) { p.Expect("["); p.Expect("]"); type += "[]"; }
        var name = p.Ident();
        object? value = null;
        if (name.EndsWith(".connect", StringComparison.Ordinal) || name.EndsWith(".timeSamples", StringComparison.Ordinal)) { SkipToPropertyEnd(p); return; }
        if (p.Peek("="))
        {
            p.Expect("=");
            if (p.Keep(name)) value = Value(p);
            else SkipValue(p);
        }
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
            case Kind.Number: p.Advance(); return new UsdaNumber(p.TextOf(token));
            case Kind.Ident: case Kind.Asset: case Kind.Path: p.Advance(); return p.TextOf(token);
        }
        if (p.Peek("[")) return List(p, "[", "]");
        if (p.Peek("(")) return List(p, "(", ")");
        if (p.Peek("{")) return Dictionary(p);
        throw p.Error($"unexpected '{(token.Kind == Kind.End ? "<end>" : p.TextOf(token))}'");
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

    private static void SkipValue(Cursor p)
    {
        if (p.Peek("[") || p.Peek("(") || p.Peek("{")) SkipBalanced(p);
        else p.Advance();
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

    private enum Kind { Ident, String, Number, Punct, Asset, Path, End }

    // A token refers to its span of the text; Text is created only when a caller reads it.
    private readonly record struct Token(Kind Kind, int Start, int Length, int Line, string? Value = null);

    private sealed class Cursor(string text, Func<string, bool>? keep)
    {
        private int position = text.IndexOf('\n') is var first and >= 0 ? first + 1 : text.Length;   // past the #usda header
        private int line = 2;
        private Token? next;

        public Token Next => next ??= Lex();
        public bool AtEnd => Next.Kind == Kind.End;
        public bool Keep(string name) => keep is null || keep(name);
        public bool Peek(string punct) => Next is { Kind: Kind.Punct } t && text[t.Start] == punct[0];
        public void Advance() { _ = Next; next = null; }
        public void Expect(string punct) { if (!Peek(punct)) throw Error($"expected '{punct}', found '{Describe(Next)}'"); Advance(); }
        public string TextOf(Token t) => t.Value ?? text.Substring(t.Start, t.Length);

        public string Ident()
        {
            if (Next.Kind != Kind.Ident) throw Error($"expected a name, found '{Describe(Next)}'");
            var value = TextOf(Next); Advance(); return value;
        }

        public string String()
        {
            if (Next.Kind != Kind.String) throw Error($"expected a string, found '{Describe(Next)}'");
            var value = Next.Value!; Advance(); return value;
        }

        public InvalidDataException Error(string message) => new($"usda-parse: {message} at line {Next.Line}.");

        private string Describe(Token t) => t.Kind == Kind.End ? "<end>" : TextOf(t);

        private Token Lex()
        {
            while (position < text.Length)
            {
                var c = text[position];
                if (c == '\n') { line++; position++; continue; }
                if (char.IsWhiteSpace(c)) { position++; continue; }
                if (c == '#') { while (position < text.Length && text[position] != '\n') position++; continue; }
                var start = position;
                if (c is '"' or '\'') return LexString(c);
                if (c is '@' or '<')
                {
                    var close = c == '@' ? '@' : '>';
                    var end = text.IndexOf(close, position + 1);
                    if (end < 0) throw new InvalidDataException($"usda-parse: unterminated {(c == '@' ? "asset path" : "path")} at line {line}.");
                    position = end + 1;
                    return new Token(c == '@' ? Kind.Asset : Kind.Path, start + 1, end - start - 1, line);
                }
                if (char.IsDigit(c) || ((c is '-' or '+' or '.') && position + 1 < text.Length && (char.IsDigit(text[position + 1]) || text[position + 1] == '.')))
                {
                    position++;
                    while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '.' or '-' or '+')) position++;
                    return new Token(Kind.Number, start, position - start, line);
                }
                if (char.IsLetter(c) || c == '_')
                {
                    position++;
                    while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '_' or ':' or '.')) position++;
                    return new Token(Kind.Ident, start, position - start, line);
                }
                if ("()[]{}=,;:".Contains(c)) { position++; return new Token(Kind.Punct, start, 1, line); }
                throw new InvalidDataException($"usda-parse: unexpected '{c}' at line {line}.");
            }
            return new Token(Kind.End, position, 0, line);
        }

        private Token LexString(char quote)
        {
            var start = position;
            var startLine = line;
            var triple = position + 2 < text.Length && text[position + 1] == quote && text[position + 2] == quote;
            var value = new StringBuilder();
            position += triple ? 3 : 1;
            while (true)
            {
                if (position >= text.Length) throw new InvalidDataException($"usda-parse: unterminated string at line {startLine}.");
                if (triple ? position + 2 < text.Length && text[position] == quote && text[position + 1] == quote && text[position + 2] == quote : text[position] == quote)
                {
                    position += triple ? 3 : 1;
                    return new Token(Kind.String, start, position - start, startLine, value.ToString());
                }
                if (text[position] == '\n') { if (!triple) throw new InvalidDataException($"usda-parse: newline in string at line {line}."); line++; }
                if (text[position] == '\\' && position + 1 < text.Length)
                {
                    var e = text[position + 1];
                    value.Append(e switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => e });
                    position += 2;
                    continue;
                }
                value.Append(text[position++]);
            }
        }
    }
}
