using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.StandardLibrary.Materials;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary><c>Sweep Body { path: lines.Supply; diameter: 2mm; bend: 10mm }</c>: a wire, or with <c>Sweep&lt;Hollow&gt;</c> a tube, bent along a Path3.</summary>
internal sealed record Path3Sweep(string Name, string PathName, Path3Geometry Path, double DiameterMm, double WallMm, double? BendMm, string MaterialReference, ResolvedMaterial Material)
{
    /// <summary>Null when the document's Sweep does not go along a Path3.</summary>
    internal static KernelResult<Path3Sweep>? TryParse(string source)
    {
        if (!source.Contains("Path3", StringComparison.Ordinal) || !source.Contains("Sweep", StringComparison.Ordinal)) return null;
        source = FirmamentSourceSpelling.Normalize(source);
        var syntax = FirmamentSyntaxParser.Parse(source); var document = syntax.Document;
        var declarations = FirmamentV2Parser.MechanicalDeclarations(document.Statements).ToArray();
        if (declarations.Where(d => d.Type.Name.Text == "Sweep").ToArray() is not [{ Name: not null, Body: not null } sweep]) return null;
        var written = sweep.Body.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Path"))?.Value;
        var layout = FirmamentSyntaxValues.Reference(written) is { } reference ? LayoutPath3.Find(document, reference) : null;
        if (layout is null && written is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Path3" } }) return null;
        if (!syntax.IsSuccess) return Fail(string.Join("; ", syntax.Diagnostics.Select(d => d.Code + ": " + d.Message)));

        var diagnostics = new List<string>();
        FirmamentV2Parser.BindMaterialDomainScope(document, "Sweep", diagnostics, bindsStatics: true);
        if (declarations.Any(d => d.Type.Name.Text == "Pmi")) diagnostics.Add("a Sweep along a Path3 does not export semantic PMI.");
        var hollow = sweep.Type.Arguments is [{ Name: null, Value: ReferenceSyntax { Name.Text: "Hollow" } }];
        if (sweep.Type.Arguments.Count > 0 && !hollow) diagnostics.Add("write Sweep, or Sweep<Hollow> for a tube.");
        var values = new FirmamentCompileTimeValues(source); var fields = new FirmamentSyntaxFields(sweep, diagnostics, bind: values.NominalExpression);
        fields.Take("Path"); var materialValue = fields.Take("Material");
        var diameter = fields.Number("Diameter", "mm"); var bend = fields.Number("Bend", "mm"); var wall = fields.Number("WallThickness", "mm");
        fields.Complete();
        if (diagnostics.Count > 0) return Fail(string.Join("; ", diagnostics));
        if (!(diameter > 1e-6)) return Fail($"'{sweep.Name.Text}' needs a diameter above zero.");
        if (!double.IsNaN(bend) && bend <= diameter / 2) return Fail(FormattableString.Invariant($"'{sweep.Name.Text}' bends at {bend:0.###} mm, measured to its centreline, which must be more than half its diameter of {diameter:0.###} mm."));
        if (hollow == double.IsNaN(wall)) return Fail(hollow ? $"'{sweep.Name.Text}' is a Sweep<Hollow>, so it needs a wallThickness." : $"'{sweep.Name.Text}' has a wallThickness, so write Sweep<Hollow>.");
        if (hollow && !(wall > 1e-6 && 2 * wall < diameter - 1e-6)) return Fail($"'{sweep.Name.Text}' needs a wall above zero and less than half its diameter.");
        Path3Geometry? path; string? why = null;
        if (layout is { } found) path = LayoutPath3.Read(found.Path, found.Layout, name => LayoutPath3.Layout(document, name), values.NominalExpression, out why, out _)?.Evaluate(null, out why);
        else path = Path3Geometry.Read(values.NominalExpression(written!));
        if (path is null) return Fail(why ?? "the path is not a Path3.");
        var material = materialValue is null ? "Standard.Materials.StainlessSteel.304_Annealed" : FirmamentSyntaxValues.Reference(materialValue) ?? "";
        var resolved = new MaterialResolver().Resolve(material);
        if (!resolved.IsSuccess || resolved.Material is null) return Fail(resolved.Message ?? $"the material '{material}' is not in the library.");
        return KernelResult<Path3Sweep>.Success(new(sweep.Name.Text, layout is null ? "Path3" : FirmamentSyntaxValues.Reference(written)!, path, diameter, hollow ? wall : 0, double.IsNaN(bend) ? null : bend, material, resolved.Material));
    }

    /// <summary>The straights and bends, checked for room, for the tube's own radius, and against running into itself.</summary>
    /// <param name="ring">Whether the two ends may meet, because it is made of pieces.</param>
    internal WireFormFeatureAir? Plan(out string? why, bool ring = false)
    {
        if (Path.Round(BendMm, out why) is not { } operations) return null;
        if (operations.OfType<WireBendAir>().FirstOrDefault(b => b.RadiusMm <= DiameterMm / 2 + 1e-6) is { } tight)
        { why = FormattableString.Invariant($"the bend at '{tight.Name}' has a centreline radius of {tight.RadiusMm:0.###} mm, which must be more than half the diameter of {DiameterMm:0.###} mm."); return null; }
        var feature = new WireFormFeatureAir(Name, DiameterMm, MaterialReference, Material, operations[0].Input, operations, WireFormAuthoring.FrameTransportPolicy) { BoreDiameterMm = WallMm > 0 ? DiameterMm - 2 * WallMm : 0 };
        if (WireFormBRepMaterializer.Validate(feature, ring) is [var first, ..])
        {
            why = first.Split(':') is ["wireform-self-intersection", var a, var b, ..] ? $"it runs into itself between '{a}' and '{b}'." : first;
            return null;
        }
        return feature;
    }

    /// <summary>Null when the document's Sweep does not go along a Path3.</summary>
    internal static KernelResult<MiterSweep.Route>? TryBuild(string source)
    {
        if (TryParse(source) is not { } parsed) return null;
        if (!parsed.IsSuccess) return KernelResult<MiterSweep.Route>.Failure(parsed.Diagnostics);
        var feature = parsed.Value;
        if (feature.Plan(out var why) is not { } plan) return KernelResult<MiterSweep.Route>.Failure([Error($"the path '{feature.PathName}' cannot be swept: {why}")]);
        var built = WireFormBRepMaterializer.Build(plan);
        return built.IsSuccess ? KernelResult<MiterSweep.Route>.Success(new(feature.Name, feature.PathName, feature.WallMm > 0 ? "Tube" : "Circle", plan.Operations.Count, plan.TotalWireLengthMm, built.Value.Body) { Join = "Bend" })
            : KernelResult<MiterSweep.Route>.Failure(built.Diagnostics);
    }

    private static KernelResult<Path3Sweep> Fail(string message) => KernelResult<Path3Sweep>.Failure([Error(message)]);
    private static KernelDiagnostic Error(string message) => new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, "firmament-sweep-path3-invalid: " + message, "FirmamentV2.Sweep");
}
