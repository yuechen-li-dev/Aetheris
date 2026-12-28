using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class TolerantStepImportTests
{
    [Theory]
    [InlineData("-1.005", "", true)]
    [InlineData("-1.005", "importTolerance: 0.001mm", false)]
    [InlineData("-1.02", "", false)]
    public void OnlyUnchangedPinnedStockCanCarryMeasuredEndpointGaps(string x, string options, bool accepted)
    {
        var text = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(2, 3, 4).Value).Value.ReplaceLineEndings("\n")
            .Replace("(-1,1.5,-2)", $"({x},1.5,-2)", StringComparison.Ordinal);
        Assert.Contains($"({x},1.5,-2)", text);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        var source = $"Model Part {{ units: mm InlineStep Stock {{ path: \"box.stp\" textSha256: \"{hash}\" {options} }} }}";
        var result = FirmamentBuildAndExport.CompileSource(source, ".", new Dictionary<string, string> { ["box.stp"] = text });
        Assert.True(accepted == result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        if (!accepted)
        {
            Assert.Contains(result.Diagnostics, d => d.Message.Contains("brep-preflight-", StringComparison.Ordinal));
            return;
        }
        var body = result.Value.RuntimeBody!;
        Assert.False(BrepExportPreflight.Validate(body, .001).IsValid);
        Assert.InRange(body.ImportQualification!.MaximumEndpointGapMillimetres, .00499, .00501);
        var restored = Step242Importer.ImportBody(result.Value.StepText);
        Assert.True(restored.IsSuccess);
        // Recovered pcurves can add up to 1% headroom to the measured gap.
        var measured = body.ImportQualification.MaximumEndpointGapMillimetres;
        Assert.InRange(restored.Value.ImportQualification!.SourceDistanceAccuracyMillimetres!.Value, measured, measured * 1.01 + 1e-12);
    }

    [Fact]
    public void HeaderSeparatesTranslatorFromOriginatingSystem()
    {
        var metadata = Step242SourceMetadataReader.ReadHeader(
            "HEADER;FILE_NAME('part.stp','',(''),('Supplier'),'Exchange 3D',' ','');ENDSEC;");
        Assert.Equal("Supplier", metadata.Organization);
        Assert.Equal("Exchange 3D", metadata.PreprocessorVersion);
        Assert.True(string.IsNullOrWhiteSpace(metadata.OriginatingSystem));
    }
}
