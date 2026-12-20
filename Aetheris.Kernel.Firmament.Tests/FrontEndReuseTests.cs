using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// The front end shares derived text within a compilation: each text is lexed once, and normalized text is taken as
/// already normal. Both rest on properties checked here.
/// </summary>
[Trait("Suite", "Language")]
public sealed class FrontEndReuseTests
{
    [Fact]
    public void SpellingNormalization_IsIdempotentOnEveryCanonicalFixture()
    {
        var root = Path.Combine(RepositoryRoot(), "fixtures", "Canonical");
        var files = Directory.EnumerateFiles(root, "*.firmament", SearchOption.AllDirectories).ToArray();
        Assert.NotEmpty(files);
        var failures = files.Where(file =>
        {
            var once = FirmamentSourceSpelling.Normalize(File.ReadAllText(file));
            return !string.Equals(once, FirmamentSourceSpelling.Normalize(once), StringComparison.Ordinal);
        }).ToArray();
        Assert.Empty(failures);
    }

    [Fact]
    public void LexingWithinACompilation_GivesEachCallerItsOwnList()
    {
        const string source = "Model Plate { units: mm; Box Body { size: [10mm, 10mm, 2mm] } }";
        var (first, second) = FirmamentSourceSpelling.WithinCompilation(() =>
        {
            var a = FirmamentLanguageAnalysisService.Lex(source);
            a.Clear();
            return (a, FirmamentLanguageAnalysisService.Lex(source));
        });
        Assert.Empty(first);
        Assert.Equal(FirmamentLanguageAnalysisService.Lex(source), second);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) return directory.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }
}
