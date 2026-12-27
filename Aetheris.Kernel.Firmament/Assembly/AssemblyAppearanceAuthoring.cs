using System.Globalization;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Assembly;

[FirmamentConstruct("Appearance", "Appearance", Context = "Declaration", Entry = "Appearance Name { Color: [0.5,0.5,0.5]; Metallic: 0; Roughness: 0.3; }", Description = "A finite preview look; shader realization stays downstream.")]
[FirmamentField("Color", "Color", FirmamentSchemaValueKind.Vector, Required = true)]
[FirmamentField("Metallic", "Metallic", FirmamentSchemaValueKind.Scalar, Required = true)]
[FirmamentField("Roughness", "Roughness", FirmamentSchemaValueKind.Scalar, Required = true)]
[FirmamentField("Opacity", "Opacity", FirmamentSchemaValueKind.Scalar, Default = "1")]
[FirmamentField("Emissive", "Emissive", FirmamentSchemaValueKind.Vector, Default = "[0,0,0]")]
public static class AssemblyAppearanceDeclaration { }
public sealed record AssemblyAppearance(string Name, AssemblyUsdMaterial Preview);

[FirmamentConstruct("PhysicalMaterial", "Material", Context = "Declaration", Entry = "Material Steel { Identity: \"steel\"; Appearance: PolishedMetal; }", Description = "Physical identity with a default appearance; this declaration does not invent engineering properties.")]
[FirmamentField("Identity", "Identity", FirmamentSchemaValueKind.String, Required = true)]
[FirmamentField("Appearance", "Appearance", FirmamentSchemaValueKind.ConstructReference, Required = true)]
[FirmamentField("Structural", "Structural", FirmamentSchemaValueKind.ConstructReference, Description = "The catalog material whose properties an Analysis uses, as Standard.Materials.Steel.ASTM_A36.")]
public static class AssemblyPhysicalMaterialDeclaration { }
public sealed record AssemblyPhysicalMaterial(string Name, string Identity, string Appearance, string? Structural = null);
public sealed record AssemblyAppearanceCatalog(IReadOnlyDictionary<string, AssemblyAppearance> Appearances,
    IReadOnlyDictionary<string, AssemblyPhysicalMaterial> Materials);
public sealed record AssemblyMaterialSelection(string Material, string? AppearanceOverride = null);
public sealed record AssemblyAppearanceBinding(string Material, string PhysicalIdentity, string Appearance,
    AssemblyUsdMaterial Preview, string Authority)
{
    /// <summary>The catalog material whose properties an Analysis uses, when the Material names one.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StructuralIdentity { get; init; }
}

/// <summary>Checked physical identity/default look and occurrence finish overrides.
/// No FEA properties or geometry selectors are inferred from display color.</summary>
internal static class AssemblyAppearanceAuthoring
{
    internal static AssemblyAppearanceCatalog Parse(ref string source, List<AssemblyDiagnostic> diagnostics,
        out IReadOnlyList<(int Start, int Length)> erasedSpans)
    {
        var appearances = new Dictionary<string, AssemblyAppearance>(StringComparer.Ordinal);
        var materials = new Dictionary<string, AssemblyPhysicalMaterial>(StringComparer.Ordinal);
        var changes = new List<(int Start, int Length)>();
        foreach (Match header in Regex.Matches(source, @"\b(?<kind>Appearance|Material)\s+(?<name>[A-Za-z_]\w*)\s*\{"))
        {
            var close = source.IndexOf('}', header.Index + header.Length);
            if (close < 0) { Error("declaration-malformed", header.Value); continue; }
            var body = source[(header.Index + header.Length)..close]; var name = header.Groups["name"].Value;
            if (body.Contains('{')) { Error("declaration-fields-invalid", name); continue; }
            var fields = Fields(body);
            var isAppearance = header.Groups["kind"].Value == "Appearance";
            var required = isAppearance ? new[] { "Color", "Metallic", "Roughness" } : new[] { "Identity", "Appearance" };
            var allowed = isAppearance ? required.Concat(["Opacity", "Emissive"]).ToArray() : [.. required, "Structural"];
            if (!required.All(fields.ContainsKey) || fields.Keys.Except(allowed).Any()) { Error("declaration-fields-invalid", name); continue; }
            if (isAppearance)
            {
                var color = Regex.Match(fields["Color"], @"^\[(?<v>[^]]+)\]$");
                var rgb = color.Success ? color.Groups["v"].Value.Split(',').Select(Number).ToArray() : [];
                var metal = Number(fields["Metallic"]); var rough = Number(fields["Roughness"]);
                var opacity = Number(fields.GetValueOrDefault("Opacity", "1"));
                var emission = Regex.Match(fields.GetValueOrDefault("Emissive", "[0,0,0]"), @"^\[(?<v>[^]]+)\]$");
                var emissive = emission.Success ? emission.Groups["v"].Value.Split(',').Select(Number).ToArray() : [];
                if (rgb.Length != 3 || emissive.Length != 3 || rgb.Concat(emissive).Concat([metal, rough, opacity]).Any(v => !double.IsFinite(v) || v < 0 || v > 1)) Error("values-invalid", name);
                else if (!appearances.TryAdd(name, new(name, new(rgb[0], rgb[1], rgb[2], metal, rough, opacity, emissive[0], emissive[1], emissive[2])))) Error("duplicate-appearance", name);
            }
            else
            {
                var identity = Regex.Match(fields["Identity"], "^\"(?<id>[^\"\\r\\n]+)\"$");
                if (!identity.Success || !Regex.IsMatch(fields["Appearance"], @"^[A-Za-z_]\w*$")) Error("material-invalid", name);
                else if (fields.TryGetValue("Structural", out var structural) && !Regex.IsMatch(structural, @"^[A-Za-z_]\w*(\.\w+)+$")) Error("structural-invalid", name);
                else if (!materials.TryAdd(name, new(name, identity.Groups["id"].Value, fields["Appearance"], structural))) Error("duplicate-material", name);
            }
            changes.Add((header.Index, close - header.Index + 1));
        }
        foreach (var material in materials.Values)
            if (!appearances.ContainsKey(material.Appearance)) Error("unknown-appearance", material.Name + ":" + material.Appearance);
        var chars = source.ToCharArray();
        foreach (var change in changes) Array.Fill(chars, ' ', change.Start, change.Length);
        source = new(chars);
        erasedSpans = changes;
        return new(appearances, materials);

        Dictionary<string, string> Fields(string body)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var matches = Regex.Matches(body, @"(?<key>[A-Za-z_]\w*)\s*:\s*(?<value>\[[^]]*\]|""[^""]*""|[^;{}]+)\s*;");
            var remaining = body;
            foreach (Match match in matches)
                if (!result.TryAdd(match.Groups["key"].Value, match.Groups["value"].Value.Trim())) Error("duplicate-field", match.Groups["key"].Value);
            foreach (Match match in matches.Cast<Match>().Reverse()) remaining = remaining.Remove(match.Index, match.Length);
            if (!string.IsNullOrWhiteSpace(remaining)) Error("declaration-fields-invalid", body);
            return result;
        }
        void Error(string code, string subject) => diagnostics.Add(new("assembly-appearance-" + code, subject));
    }

    internal static AssemblyMaterialSelection? Selection(string body, List<AssemblyDiagnostic> diagnostics)
    {
        var fields = Regex.Matches(body, @"\b[Mm]aterial\s*:\s*(?<material>[A-Za-z_]\w*)(?:\s+with\s*\{\s*Appearance\s*:\s*(?<look>[A-Za-z_]\w*)\s*;\s*\})?\s*;");
        if (fields.Count > 1 || Regex.Matches(body, @"\b[Mm]aterial\s*:").Count != fields.Count)
            diagnostics.Add(new("assembly-appearance-selection-invalid", "Expected one Material identity and optional with { Appearance: Name; } override."));
        return fields.Count == 1 ? new(fields[0].Groups["material"].Value, fields[0].Groups["look"].Success ? fields[0].Groups["look"].Value : null) : null;
    }

    internal static bool OwnsSelectionField(string name) => FirmamentV2.Syntax.FirmamentSyntaxFields.SameField(name, "Material");

    internal static AssemblyIr Bind(AssemblyIr ir, AssemblyAppearanceCatalog? catalog, List<AssemblyDiagnostic> diagnostics)
    {
        // Locally solved subassemblies retain selections until the root catalog binds them.
        if (catalog is null) return ir;
        var byId = ir.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        return ir with { Instances = ir.Instances.Select(instance =>
        {
            if (instance.Kind == AssemblyInstanceKind.Assembly) return instance;
            var selection = instance.MaterialSelection;
            for (var at = instance; selection is null && at.ParentStableId is { } above && byId.TryGetValue(above, out var parent); at = parent) selection = parent.MaterialSelection;
            if (selection is null) return instance;
            if (!catalog.Materials.TryGetValue(selection.Material, out var material))
            { diagnostics.Add(new("assembly-appearance-unknown-material", instance.Path + ":" + selection.Material)); return instance; }
            var look = selection.AppearanceOverride ?? material.Appearance;
            if (!catalog.Appearances.TryGetValue(look, out var appearance))
            { diagnostics.Add(new("assembly-appearance-unknown-appearance", instance.Path + ":" + look)); return instance; }
            return instance with { Appearance = new(material.Name, material.Identity, look, appearance.Preview,
                selection.AppearanceOverride is null ? "physical-material-default" : "with-appearance-override") { StructuralIdentity = material.Structural } };
        }).ToArray() };
    }

    private static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN;
}
