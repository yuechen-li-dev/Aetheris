using Aetheris.Kernel.Firmament.Diagnostics;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentDocumentCoherenceValidationTests
{
    [Fact]
    public void Compiler_Accepts_UniqueFeatureIds()
    {
        var result = CompileFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m2a-valid-two-primitives-distinct-ids.firmament");
        Assert.True(result.Compilation.IsSuccess);
    }

    [Fact]
    public void Compiler_Rejects_DuplicateFeatureId_Deterministically()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Corpus/valid/m2a-valid-two-primitives-distinct-ids.firmament")
            .ReplaceRequired("id: cap", "id: base");
        var first = FirmamentCorpusHarness.Compile(source).Compilation;
        var second = FirmamentCorpusHarness.Compile(source).Compilation;
        Assert.False(first.IsSuccess);
        Assert.False(second.IsSuccess);
        var diagnostic = Assert.Single(first.Diagnostics);
        Assert.Equal($"[{FirmamentDiagnosticCodes.ReferenceDuplicateFeatureId.Value}] Feature-producing op 'sphere' at index 1 reuses duplicate feature id 'base'.", diagnostic.Message);
        Assert.Equal(diagnostic.Message, Assert.Single(second.Diagnostics).Message);
    }

    [Fact]
    public void Compiler_Rejects_PatternLinear_With_Primitive_Source_Feature()
    {
        var result = CompileFixture("fixtures/Compatibility/LegacyV1/Corpus/invalid/p2_invalid_pattern_source_primitive.firmament");

        Assert.False(result.Compilation.IsSuccess);
        var diagnostic = Assert.Single(result.Compilation.Diagnostics);
        Assert.Equal(
            $"[{FirmamentDiagnosticCodes.PatternInvalidFieldValue.Value}] Pattern op 'pattern_linear' at index 1 uses unsupported source feature id 'hole_marker_1'; only 'subtract' boolean features are currently patternable.",
            diagnostic.Message);
    }

    [Fact]
    public void Compiler_Leaves_SelectorShapedValidationTargets_Unresolved()
    {
        const string source = """
        firmament:
          version: 1
        
        model:
          name: demo
          units: mm
        
        ops[3]:
          -
            op: box
            id: base
            size[3]:
              1
              2
              3
          -
            op: expect_exists
            target: base.top_face
          -
            op: expect_selectable
            target: base.edges
            count: 1
        """;

        var compiler = new FirmamentCompiler();
        var result = compiler.Compile(new FirmamentCompileRequest(new FirmamentSourceDocument(source)));

        Assert.True(result.Compilation.IsSuccess);
    }

    private static FirmamentCompileResult CompileFixture(string fixturePath)
    {
        var fixtureText = FirmamentCorpusHarness.ReadFixtureText(fixturePath);
        var compiler = new FirmamentCompiler();
        return compiler.Compile(new FirmamentCompileRequest(new FirmamentSourceDocument(fixtureText)));
    }
}
