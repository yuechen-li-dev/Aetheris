using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A layout makes no material, so a member it cannot hold would otherwise vanish without a message.</summary>
[Trait("Suite", "Language")]
public sealed class ConceptLayoutAdmissionTests
{
    private static string Part(string layout) => "Model M {\n  units: mm\n  Concept Struct skeleton {\n    Point3 A { position: [0mm,0mm,0mm] }\n    Point3 B { position: [9mm,0mm,0mm] }\n"
        + $"    {layout}\n  }}\n  Box Body {{ size: [10mm, 10mm, 10mm] }}\n}}";

    [Theory]
    [InlineData("Banana Rail { from: A; to: B }", "firmament-layout-member-unknown", "cannot hold a 'Banana'")]
    [InlineData("Line4 Rail { from: A; to: B }", "firmament-layout-member-unknown", "Did you mean Line2?")]
    [InlineData("line3 Rail { from: A; to: B }", "firmament-layout-member-unknown", "Did you mean Line3?")]
    [InlineData("Line3 Rail { from: A; to: Nowhere }", "firmament-layout-point-unknown", "goes to 'Nowhere'")]
    public void WhatALayoutCannotReadIsRefusedWhereItStands(string layout, string code, string says)
    {
        var source = Part(layout);
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        var located = FirmamentFrontendSchemas.SelectAuthored(source).LocatedDiagnostics.Single();
        Assert.Equal(code, located.Code);
        Assert.Contains(says, located.Message);
        Assert.StartsWith(code == "firmament-layout-point-unknown" ? "Nowhere" : layout.Split(' ')[0], source[located.SourceSpan!.Start..]);
        Assert.Contains(FirmamentLanguageAnalysisService.Analyze(source, "m", "1").Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void PointsAndLinesInSpaceAreHeld() => Assert.True(FirmamentBuildAndExport.CompileSource(Part("Line3 Rail { from: A; to: B }")).IsSuccess);

    /// <summary>The list of members is written by hand, so every fixture that is meant to build holds it to account.</summary>
    [Fact]
    public void NoFixtureLosesALayoutMember()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures"));
        var wrong = Directory.EnumerateFiles(root, "*.firm*", SearchOption.AllDirectories).Where(f => !f.Contains("Invalid", StringComparison.Ordinal))
            .SelectMany(f => { var source = File.ReadAllText(f); return !source.Contains("Concept Struct", StringComparison.Ordinal) ? [] :
                ConceptLayoutAdmission.Check(source, FirmamentSyntaxParser.Parse(source).Document).Select(d => $"{Path.GetRelativePath(root, f)}({d.Line}): {d.Message}"); }).ToArray();
        Assert.Equal([], wrong);
    }
}
