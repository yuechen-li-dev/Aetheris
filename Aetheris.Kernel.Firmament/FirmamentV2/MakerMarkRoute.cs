using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class MakerMarkRoute
{
    internal const string Code = "firmament-maker-mark";
    internal sealed record Request(string Source, string Name, string Host, ConstructionPlane Frame, string Asset,
        string Digest, (double U, double V) Origin, double Depth)
    {
        internal KernelResult<BrepBody> Apply(BrepBody body, string? directory, IReadOnlyDictionary<string, string>? resources)
        {
            try
            {
                string svg;
                if (resources?.TryGetValue(Asset, out var provided) == true) svg = provided;
                else
                {
                    if (directory is null) return Failure<BrepBody>("The external SVG needs the source directory or an in-memory resource.");
                    var file = new FileInfo(Path.Combine(directory, Asset));
                    if (file.Length > 65_536) return Failure<BrepBody>("The SVG exceeds the maker mark size budget.");
                    svg = File.ReadAllText(file.FullName, Encoding.UTF8);
                }
                svg = svg.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(svg)));
                if (!digest.Equals(Digest, StringComparison.OrdinalIgnoreCase)) return Failure<BrepBody>("The SVG digest does not match sha256.");
                return KernelResult<BrepBody>.Success(PlanarCapEngraving.EngraveSvg(body, Frame, svg, Origin, Depth));
            }
            catch (Exception error) when (error is IOException or XmlException or ArgumentException or UnauthorizedAccessException)
            {
                return Failure<BrepBody>(error.Message);
            }
        }
    }

    internal static KernelResult<Request?> Bind(string source)
    {
        if (!source.Contains("MakerMark ", StringComparison.Ordinal) && !source.Contains("MakerMark\t", StringComparison.Ordinal)
            && !source.Contains("MakerMark\n", StringComparison.Ordinal) && !source.Contains("MakerMark\r", StringComparison.Ordinal))
            return KernelResult<Request?>.Success(null);
        var declarations = FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).ToArray();
        var marks = declarations.Where(d => d.Type.Name.Text == "MakerMark").ToArray();
        if (marks.Length == 0) return KernelResult<Request?>.Success(null);
        if (marks is not [var mark] || mark.Name is null || mark.Body is null || mark.Type.Arguments.Count != 0 || mark.Modifiers.Count != 0)
            return Failure<Request?>("A Compose body admits one named MakerMark inside Modify.");
        var owner = declarations.SingleOrDefault(d => d.Type.Name.Text == "Modify" && d.Body?.Statements.Contains(mark) == true);
        if (owner?.Name is null || !declarations.Any(d => d.Type.Name.Text == "Compose" && d.Name?.Text == owner.Name.Text))
            return Failure<Request?>("MakerMark needs a Modify block targeting a Compose body.");

        var problems = new List<string>();
        var fields = new FirmamentSyntaxFields(mark, problems);
        var plane = fields.Word("On");
        var asset = Text(fields.Take("Svg"));
        var digest = Text(fields.Take("Sha256"));
        var originValid = fields.Vector("Origin", "mm", out var uv) && uv.Length == 2;
        var depthValid = fields.Measure("Depth", "mm", out var depth) && depth > 0d;
        fields.Complete();
        if (problems.Count > 0) return Failure<Request?>(string.Join(" | ", problems));
        if (asset is null || !asset.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || asset.IndexOfAny(['/', '\\', ':']) >= 0
            || digest is null || digest.Length != 64 || !digest.All(Uri.IsHexDigit) || !originValid || !depthValid || plane is null)
            return Failure<Request?>("Provide on, a sibling SVG path, sha256, a two-coordinate origin and a positive depth.");
        if (!ConceptIrResolver.TryResolveConstructionPlane(source, plane, out var frame, out var problem))
            return Failure<Request?>(problem ?? "The engraving construction plane could not be resolved.");
        var mask = owner.Body!.Statements.Count == 1 ? owner.Span : mark.Span;
        var stripped = source.ToCharArray();
        for (var i = mask.Start; i < mask.Start + mask.Length; i++)
            if (stripped[i] is not ('\r' or '\n')) stripped[i] = ' ';
        return KernelResult<Request?>.Success(new(new string(stripped), mark.Name.Text, owner.Name.Text, frame!, asset, digest, (uv[0], uv[1]), depth));
    }

    private static string? Text(ExpressionSyntax? value) => value is LiteralSyntax { Kind: LiteralKind.String } literal ? literal.Raw[1..^1] : null;

    private static KernelResult<T> Failure<T>(string message) => KernelResult<T>.Failure([
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, Code + "-invalid: " + message, "FirmamentV2.MakerMark")]);
}
