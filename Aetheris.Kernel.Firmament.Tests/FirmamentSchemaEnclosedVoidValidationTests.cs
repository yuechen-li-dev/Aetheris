using Aetheris.Kernel.Firmament.Diagnostics;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentSchemaEnclosedVoidValidationTests
{
    [Fact]
    public void Compile_BlindHole_Remains_Allowed_UnderDefaultPolicy()
    {
        var result = CompileFixture("fixtures/Compatibility/LegacyV1/Examples/p1_blind_hole_on_face_semantic.firmament");

        Assert.True(result.Compilation.IsSuccess);
        Assert.DoesNotContain(
            result.Compilation.Diagnostics,
            diagnostic => diagnostic.Message.Contains(FirmamentDiagnosticCodes.SchemaEnclosedVoidsNotAllowed.Value, StringComparison.Ordinal));
    }

    private static FirmamentCompileResult Compile(string source)
    {
        var compiler = new FirmamentCompiler();
        return compiler.Compile(new FirmamentCompileRequest(new FirmamentSourceDocument(source)));
    }

    private static FirmamentCompileResult CompileFixture(string fixturePath)
        => Compile(FirmamentCorpusHarness.ReadFixtureText(fixturePath));
}
