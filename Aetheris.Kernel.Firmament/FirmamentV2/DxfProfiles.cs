using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Firmament.Drafting;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary><c>Profile Outline = Dxf { file: "plate.dxf" }</c>: an outline drawn elsewhere. It is written out as an ordinary layout and
/// Profile before the source is compiled, so everything that works on a Profile works on this one.</summary>
internal static class DxfProfiles
{
    internal const string Code = "firmament-dxf-profile-invalid";
    private const int Largest = 16 * 1024 * 1024;

    /// <param name="Source">The source with every drawn Profile written out, each on the line where it was stated.</param>
    internal sealed record Expansion(string Source, IReadOnlyList<(string Message, FirmamentV2SourceSpan At)> Problems, Func<FirmamentV2SourceSpan, FirmamentV2SourceSpan> Authored);

    /// <summary>Cheap: most source has no drawn Profile and is not parsed here.</summary>
    internal static bool Mentioned(string source) => source.Contains("Dxf", StringComparison.Ordinal);

    /// <summary>The text of a file next to the source: one of the given documents, or on disk.</summary>
    internal static Func<string, string?> Beside(string? directory, IReadOnlyDictionary<string, string>? resources) => file =>
        resources is null ? directory is null ? null : FromDisk(Path.Combine(directory, file))
        : resources.TryGetValue(file, out var text) || !string.IsNullOrEmpty(directory) && resources.TryGetValue(directory.Replace('\\', '/').TrimEnd('/') + "/" + file, out text) ? text : null;

    internal static string? FromDisk(string path) => new FileInfo(path) is { Exists: true, Length: <= Largest } ? DxfText.Decode(File.ReadAllBytes(path)) : null;

    /// <summary>Null when the source has no drawn Profile.</summary>
    internal static Expansion? Expand(string source, Func<string, string?> beside)
    {
        if (!Mentioned(source)) return null;
        var edits = new List<FirmamentSourceLowering.Edit>(); var problems = new List<(string, FirmamentV2SourceSpan)>();
        foreach (var profile in FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document))
        {
            if (profile is not { Type.Name.Text: "Profile", Name: { } name, Initializer: ObjectSyntax { Name: null, Type: ReferenceSyntax { Name.Text: "Dxf" } } drawing }) continue;
            // One line, so that every line after it keeps its number.
            if (Outline(name.Text, drawing, beside, (message, at) => problems.Add((message, at))) is { } text)
                edits.Add(new(profile.Span.Start, profile.Span.Length, text, profile.Span));
        }
        if (edits.Count + problems.Count == 0) return null;
        edits.Sort((a, b) => a.Start.CompareTo(b.Start));
        var expansion = new Expansion(FirmamentSourceLowering.Apply(source, edits), problems, span => FirmamentSourceLowering.Authored(edits, span));
        if (problems.Count > 0) return expansion;
        lock (Recent)
        {
            Recent.RemoveAll(r => r.Source == source); Recent.Add((source, expansion));
            if (Recent.Count > 8) Recent.RemoveAt(0);
        }
        return expansion;
    }

    // For places only. The drawing itself is read every time, as its file may have changed.
    private static readonly List<(string Source, Expansion Expansion)> Recent = [];
    internal static Expansion? Latest(string source)
    {
        if (!Mentioned(source)) return null;
        lock (Recent) return Recent.Find(r => r.Source == source).Expansion;
    }

    private static string? Outline(string name, ObjectSyntax drawing, Func<string, string?> beside, Action<string, FirmamentV2SourceSpan> refuse)
    {
        var bad = false; void Refuse(string message, FirmamentV2SourceSpan? at = null) { bad = true; refuse(message, at ?? drawing.Span); }
        var given = new Dictionary<string, FieldSyntax>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in drawing.Body.Statements)
            if (statement is not FieldSyntax field || !new[] { "file", "layer", "units", "origin", "sha256" }.Contains(field.Name.Text, StringComparer.OrdinalIgnoreCase))
                Refuse("A Dxf Profile takes file, layer, units, origin and sha256.", statement.Span);
            else if (!given.TryAdd(field.Name.Text, field)) Refuse($"{field.Name.Text} is given twice.", field.Span);
        string? Text(string field)
        {
            if (given.GetValueOrDefault(field) is not { } f) return null;
            if (f.Value is LiteralSyntax { Kind: LiteralKind.String } text && text.Raw.Length > 2) return text.Raw[1..^1];
            Refuse($"{field} is a text in quotes.", f.Span); return null;
        }
        var (file, layer, digest) = (Text("file"), Text("layer"), Text("sha256"));
        var units = given.GetValueOrDefault("units") is { } u ? FirmamentSyntaxValues.Reference(u.Value) : null;
        if (given.ContainsKey("units") && units is not ("mm" or "inch")) Refuse("units is mm or inch.", given["units"].Span);
        double[] origin = [0, 0];
        if (given.GetValueOrDefault("origin") is { } o && !(FirmamentSyntaxValues.Vector(o.Value, "mm", out origin) && origin.Length == 2)) Refuse("origin is a point of the drawing with units, such as [10mm, 0mm].", o.Span);
        if (file is null) { if (!bad) Refuse("A Dxf Profile needs the name of its file, such as file: \"plate.dxf\"."); return null; }
        if (bad) return null;
        var fileAt = given["file"].Span;
        if (file.IndexOfAny(['/', '\\', ':']) >= 0) { Refuse("Give the name of a file in the same folder as this source.", fileAt); return null; }
        if (beside(file) is not { } text) { Refuse($"There is no readable {file} next to this source.", fileAt); return null; }
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal))));
        if (digest is not null && !digest.Equals(hash, StringComparison.OrdinalIgnoreCase)) { Refuse($"{file} is not the drawing this was made with. Its sha256 is {hash}.", given["sha256"].Span); return null; }

        var stated = units switch { "mm" => 1d, "inch" => 25.4, _ => (double?)null };
        var read = DxfReader.Read(text, layer, stated, outlineOnly: true);
        if (read.Sheet is not { } sheet) { Refuse($"{file}: {read.Problem}", given.GetValueOrDefault("layer")?.Span ?? fileAt); return null; }
        if (read.Unit is null && stated is null) { Refuse($"{file} does not state its unit. Add units: mm or units: inch.", fileAt); return null; }
        if (read.Unit is { } own && stated is { } said && own != said) { Refuse($"{file} states another unit itself. Remove units.", given["units"].Span); return null; }
        var (guides, loops, findings) = Drafter.Shape(sheet, new(origin[0], origin[1]));
        foreach (var finding in findings.Where(f => f.Kind == FindingKind.Refused))
            Refuse($"{file}: {finding.Message}" + (layer is null && read.Layers.Count > 1 && finding.Message.Contains("separate outlines", StringComparison.Ordinal) ? " Or name its layer." : ""), fileAt);
        if (bad) return null;
        static string Line(string text) => string.Join(' ', text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return $"Concept Struct {name}Dxf on XY {{ {Line(guides)} }} Profile {name} using {name}Dxf {{ {Line(loops)} }}";
    }
}
