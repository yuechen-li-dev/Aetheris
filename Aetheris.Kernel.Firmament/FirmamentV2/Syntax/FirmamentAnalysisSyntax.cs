namespace Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

/// <summary>Which declarations are engineering analyses. The solver project owns what they mean.</summary>
public static class FirmamentAnalysisSyntax
{
    public const string LinearElastic = "LinearElastic", Vibration = "Vibration";

    public static bool Is(DeclarationSyntax declaration) => declaration.Type.Name.Text is LinearElastic or Vibration
        && declaration.Modifiers.Any(m => m.Name.Text is "Analysis" or "analysis");

    /// <summary>A cheap refusal before a source is parsed.</summary>
    public static bool Mentions(string source) => source.Contains(LinearElastic, StringComparison.Ordinal) || source.Contains(Vibration, StringComparison.Ordinal);
}
