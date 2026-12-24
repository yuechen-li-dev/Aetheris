using Xunit;

namespace Aetheris.PlasticShell.Tests;

public sealed class MoldSuggestionTests
{
    [Fact]
    [Trait("Category", "Slow")]
    public void AuthoredGateAndEjectorsAreComparedWithAnEligibleAlternative()
    {
        var source = Read("gated-plate");
        var baseline = Compile(source);
        var result = Compile(Request(source, "Gate, Ejector"));
        var gate = Suggestion(result, MoldSuggestionKind.Gate);
        Assert.Equal(MoldSuggestionStatus.Differs, gate.Status);
        Assert.True(gate.Selected!.Utility > gate.Declared!.Utility);
        Assert.True(gate.Selected.Metrics["filledFraction"] > .99);
        Assert.NotEqual(gate.Selected.Declarations, gate.Declared.Declarations);
        var ejector = Suggestion(result, MoldSuggestionKind.Ejector);
        Assert.Equal(MoldSuggestionStatus.Declared, ejector.Status);
        Assert.Same(ejector.Declared, ejector.Selected);
        Assert.Equal(baseline.PartStep, result.PartStep);
        Assert.Equal(baseline.Diagnostics, result.Diagnostics);
        Assert.Equal(baseline.Report!.Measurements, result.Report!.Measurements);
        Assert.Equal(baseline.Intent!.Gates, result.Intent!.Gates);
        Assert.Equal(baseline.Intent.Ejectors, result.Intent.Ejectors);
        Assert.NotNull(baseline.Report.Flow);
        Assert.Equal(baseline.Report.Flow.MaximumFlowRatio, result.Report.Flow!.MaximumFlowRatio);

        var accepted = ReplaceDeclaration(source, "Gate main", gate.Selected.Declarations);
        var reviewed = Suggestion(Compile(Request(accepted, "Gate")), MoldSuggestionKind.Gate);
        Assert.Equal(MoldSuggestionStatus.Declared, reviewed.Status);
        Assert.True(reviewed.Declared!.Eligible);
    }

    [Fact]
    public void TwoGateLayoutsMeasureBalanceAndRetainTheSecondGate()
    {
        var source = Read("gated-plate");
        source = ReplaceDeclaration(source, "Gate main", """
            Gate main { kind: Edge; at: [60mm, 0mm, 0mm] }
            Gate rear { kind: Edge; at: [-60mm, 0mm, 0mm] }
            """);
        var gate = Suggestion(Compile(Request(source, "Gate")), MoldSuggestionKind.Gate);
        Assert.True(gate.Declared!.Eligible);
        Assert.InRange(gate.Declared.Metrics["gateBalance"], .85, 1);
        Assert.All(gate.Candidates.Where(c => c.Eligible), c =>
        {
            Assert.InRange(c.Metrics["gateBalance"], 0, 1);
            Assert.Contains("Gate rear { kind: Edge; at: [-60mm, 0mm, 0mm] }", c.Declarations);
        });
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void CorePinsCoverRibsAndStandoffsWhileComparingTheAuthoredSet()
    {
        var result = Compile(Request(Read("drafted-electronics-enclosure"), "Ejector"));
        var pins = Suggestion(result, MoldSuggestionKind.Ejector);
        Assert.Equal(MoldSuggestionStatus.Differs, pins.Status);
        Assert.True(pins.Selected!.Utility > pins.Declared!.Utility);
        Assert.InRange(pins.Selected.Metrics["featureCoverage"], .01, .99);
        Assert.Equal(4, pins.Selected.Metrics["count"]);
        Assert.Contains(pins.Candidates, c => c.Rejections.Any());
        Assert.Contains(result.Report!.Provenance!.FaceGroups, f => f.TrimmedBy.Count > 0);
    }

    [Theory]
    [InlineData(0, MoldSuggestionStatus.Declared)]
    [InlineData(2, MoldSuggestionStatus.Differs)]
    public void PartingFindsTheRodSilhouetteIndependentlyOfTheAuthoredPlane(int height, MoldSuggestionStatus status)
    {
        var source = Read("rod-split");
        var request = ReplaceDeclaration(source, "parting:", $"parting: Plane {{ origin: [0mm, 0mm, {height}mm] }}");
        if (height != 0) request = ReplaceDeclaration(request, "inserts:", "");
        var parting = Suggestion(Compile(Request(request, "Parting")), MoldSuggestionKind.Parting);
        Assert.Equal(status, parting.Status);
        Assert.Equal(0, parting.Selected!.Metrics["height"], 6);
        Assert.Equal(height, parting.Declared!.Metrics["maximumSilhouetteOffset"], 6);
    }

    [Fact]
    public void RodPartingProposalEnablesTheExistingInsertSplitWhenAuthored()
    {
        var source = ReplaceDeclaration(Read("rod-split"), "parting:", "");
        var review = MoldFirmament.Compile(Request(source, "Parting"));
        var parting = Suggestion(review, MoldSuggestionKind.Parting);
        Assert.Equal(MoldSuggestionStatus.Proposed, parting.Status);
        Assert.Null(review.CavityStep);
        Assert.Contains(review.Diagnostics, d => d.Code == MoldDiagnosticCodes.InsertsUnavailable);
        var applied = Compile(AddToMold(source, parting.Selected!.Declarations));
        Assert.NotNull(applied.CavityStep);
        Assert.NotNull(applied.CoreStep);
        Assert.NotEmpty(applied.Report!.Inserts!.SplitFaces!);
    }

    [Fact]
    public void TheRodSilhouetteSpansSeveralHeightsWithAnObliquePull()
    {
        var source = ReplaceDeclaration(Read("rod-split"), "pull:", "pull: [0.5, 0, 0.866025403784]");
        source = ReplaceDeclaration(ReplaceDeclaration(source, "parting:", ""), "inserts:", "");
        var parting = Suggestion(Compile(Request(source, "Parting")), MoldSuggestionKind.Parting);
        Assert.Equal(MoldSuggestionStatus.Unavailable, parting.Status);
        var candidate = Assert.Single(parting.Candidates);
        Assert.InRange(candidate.Metrics["maximumSilhouetteHeight"] - candidate.Metrics["minimumSilhouetteHeight"], 19.9, 20.1);
        Assert.Contains(candidate.Rejections, reason => reason.Contains("Stepped or contoured", StringComparison.Ordinal));
    }

    [Fact]
    public void NoEligibleToolsOrUniqueSilhouetteRetainReasons()
    {
        var source = Read("drafted-hollow-cover").Replace("stage: Tooling", "stage: Concept\n  cosmetic: [side(+pull), side(-pull)]", StringComparison.Ordinal);
        var report = Compile(Request(source, "Gate, Ejector")).Report!;
        Assert.Empty(report.Gates!);
        Assert.Empty(report.Ejectors!);
        foreach (var suggestion in report.Suggestions!)
        {
            Assert.Equal(MoldSuggestionStatus.Unavailable, suggestion.Status);
            Assert.Null(suggestion.Sidecar);
            Assert.NotEmpty(suggestion.Candidates);
            Assert.All(suggestion.Candidates, c => Assert.NotEmpty(c.Rejections));
            Assert.Contains(suggestion.Candidates, c => c.Rejections.Any(r => r.Contains("cosmetic", StringComparison.Ordinal)));
        }
        var parting = Suggestion(Compile(Request(Read("block-mid-parting"), "Parting")), MoldSuggestionKind.Parting);
        Assert.Equal(MoldSuggestionStatus.Unavailable, parting.Status);
        Assert.NotEmpty(parting.Declared!.Rejections);
    }

    [Theory]
    [InlineData("Gate")]
    [InlineData("[Gate, Gate]")]
    [InlineData("[Unknown]")]
    public void SuggestRequiresAListOfUniqueKnownNames(string selection)
    {
        var result = MoldFirmament.Compile(AddToMold(Read("drafted-hollow-cover"), $"suggest: {selection}"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.SuggestionInvalid);
    }

    private static MoldSuggestionEvidence Suggestion(MoldCompileResult result, MoldSuggestionKind kind) =>
        Assert.Single(result.Report!.Suggestions!, s => s.Kind == kind);

    private static MoldCompileResult Compile(string source)
    {
        var result = MoldFirmament.Compile(source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        return result;
    }

    private static string Request(string source, string suggestions) => AddToMold(source, $"suggest: [{suggestions}]");

    private static string AddToMold(string source, string declaration) => source.Insert(source.LastIndexOf('}'), $"  {declaration}\n");

    private static string ReplaceDeclaration(string source, string startsWith, string declaration)
    {
        var lines = source.Split('\n');
        var old = Assert.Single(lines, l => l.TrimStart().StartsWith(startsWith, StringComparison.Ordinal));
        return source.Replace(old, declaration, StringComparison.Ordinal);
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "..", "..", "..", "..", "fixtures", "Canonical", "Mold", name + ".firmament"));
}
