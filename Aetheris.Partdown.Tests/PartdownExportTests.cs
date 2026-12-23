using System.Text.Json;
using Aetheris.Partdown;
using Xunit;

namespace Aetheris.Partdown.Tests;

/// <summary>ShapeKit is not part of this repository, so its two exports of the pedestal are recorded in <c>data</c>.</summary>
public sealed class PartdownExportTests
{
    private static string Data(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", name)).Replace("\r", "");
    private static PartdownSource Pedestal => new(Data("pedestal.part"));
    private static string Recorded(string partdown) => Data(partdown.Contains("zz_aetheris_") ? "pedestal-probe.step" : "pedestal.step");
    private static Dictionary<string, int[]> Faces(string json) => JsonDocument.Parse(json).RootElement.GetProperty("faces").EnumerateObject()
        .ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.GetInt32()).ToArray());

    [Fact]
    public void EveryNameIsTheFaceShapeKitAttachedItTo()
    {
        var result = PartdownExport.Run(Pedestal, Recorded, ["bolts[2].wall"]);
        var faces = Faces(result.FaceNames);
        Assert.Equal([526], faces["bore.wall"]);
        Assert.Equal([519], faces["base.bottom"]);
        Assert.Equal([533, 561, 582, 603], faces["bolts.wall"]);
        Assert.Equal([582], faces["bolts[2].wall"]); // one hole of the group, not all four
        Assert.Contains("bore.floor", result.Unresolved); // a through hole has none
        Assert.DoesNotContain("zz_aetheris_", result.Step);
        var root = JsonDocument.Parse(result.FaceNames).RootElement;
        Assert.Equal(30, root.GetProperty("parameters").GetProperty("bore_d").GetProperty("value").GetDouble());
    }

    [Fact]
    public void ANameThatIsNotThereIsRefusedWhenItWasAskedFor()
    {
        var error = Assert.Throws<PartdownException>(() => PartdownExport.Run(Pedestal, Recorded, ["bore.floor"]));
        Assert.Contains("bore.floor", error.Message);
        Assert.Throws<PartdownException>(() => PartdownExport.Run(Pedestal, Recorded, ["bore.wall) hole(x"]));
    }

    [Fact]
    public void NamesFromAnotherSolidAreRefused()
    {
        var error = Assert.Throws<PartdownException>(() => PartdownExport.Run(Pedestal,
            text => Recorded(text).Replace(text.Contains("zz_aetheris_") ? "CYLINDRICAL_SURFACE('',#152,15.)" : "\0", "CYLINDRICAL_SURFACE('',#152,16.)")));
        Assert.Contains("same solid", error.Message);
    }

    [Fact]
    public void ParametersKeepTheirRangeAndOnlyTheirValueChanges()
    {
        var bore = Pedestal.Parameters.Single(p => p.Name == "bore_d");
        Assert.Equal((30d, 20d, 36d), (bore.Value, bore.Minimum, bore.Maximum));
        var changed = Pedestal.With(new Dictionary<string, double> { ["bore_d"] = 25.4 });
        Assert.Equal(Pedestal.Text.Replace("param bore_d: length = 30 in", "param bore_d: length = 25.4 in"), changed.Text);
        Assert.Throws<PartdownException>(() => Pedestal.With(new Dictionary<string, double> { ["bore_d"] = 40 }));
        Assert.Throws<PartdownException>(() => Pedestal.With(new Dictionary<string, double> { ["bored"] = 30 }));
    }

    [Fact]
    public void TheNamesFileRecordsTheFileItCameFromWhateverValuesWereSet()
    {
        var built = PartdownExport.Run(Pedestal.With(new Dictionary<string, double> { ["bore_d"] = 32 }), Recorded, sourceFile: "pedestal.part");
        var root = JsonDocument.Parse(built.FaceNames).RootElement;
        var own = JsonDocument.Parse(PartdownExport.Run(Pedestal, Recorded).FaceNames).RootElement;
        Assert.Equal("pedestal.part", root.GetProperty("sourceFile").GetString());
        Assert.Equal(own.GetProperty("sourceSha256").GetString(), root.GetProperty("sourceSha256").GetString());
        Assert.Equal(32, root.GetProperty("parameters").GetProperty("bore_d").GetProperty("value").GetDouble());
        Assert.False(own.TryGetProperty("sourceFile", out _));
    }

    [Fact]
    public void AnAssemblyOrAnotherVersionIsRefused()
    {
        Assert.Throws<PartdownException>(() => new PartdownSource("partdown 2\nassembly \"A\" { }"));
        Assert.Throws<PartdownException>(() => new PartdownSource("partdown 1\npart \"A\" { }"));
    }
}
