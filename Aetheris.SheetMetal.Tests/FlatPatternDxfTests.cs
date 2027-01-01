using Xunit;

namespace Aetheris.SheetMetal.Tests;

/// <summary>What a laser shop cuts from: one closed set of true curves at full size, with bends on layers of their own.</summary>
public sealed class FlatPatternDxfTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }

    [Theory]
    [InlineData("l-bracket-multiple-holes.firmament")]
    [InlineData("electronics-tray.firmament")]
    public void TheCutLayerClosesAtTrueSizeAndBendsAreApart(string file)
    {
        var path = Path.Combine(Root(), "fixtures/Canonical/SheetMetal", file);
        var part = SheetMetalFirmament.Compile(File.ReadAllText(path), path).Part!; var flat = SheetMetalFlattener.Flatten(part, part.FlatPatternPolicy);
        var entities = Entities(SheetMetalDxfWriter.Render(part, flat));
        var cut = entities.Where(e => e.Layer == "CUT").ToArray();

        // Every end of an open curve meets exactly one other, so the cutter never stops short or runs a line twice.
        var ends = cut.Where(e => e.Type != "CIRCLE").SelectMany(e => e.Ends).GroupBy(p => (Math.Round(p.X, 3), Math.Round(p.Y, 3))).ToArray();
        Assert.NotEmpty(ends); Assert.All(ends, g => Assert.Equal(2, g.Count()));
        Assert.Equal(flat.Bounds!.Width, ends.Max(g => g.Key.Item1) - ends.Min(g => g.Key.Item1), 2);
        Assert.Equal(flat.Bounds.Height, ends.Max(g => g.Key.Item2) - ends.Min(g => g.Key.Item2), 2);
        Assert.Equal(flat.BendLines.Count, entities.Count(e => e.Layer.StartsWith("BEND", StringComparison.Ordinal)));
    }

    private sealed record Entity(string Type, string Layer, (double X, double Y)[] Ends);

    private static Entity[] Entities(string dxf)
    {
        var pairs = dxf.Split("\r\n").Chunk(2).Where(p => p.Length == 2).Select(p => (Code: int.Parse(p[0]), Value: p[1])).ToArray();
        var start = Array.IndexOf(pairs, (2, "ENTITIES")) + 1; var found = new List<Entity>();
        for (var i = start; pairs[i] != (0, "ENDSEC");)
        {
            var next = i + 1; while (pairs[next].Code != 0) next++;
            var own = pairs[i..next]; double N(int code) => double.Parse(own.First(p => p.Code == code).Value, System.Globalization.CultureInfo.InvariantCulture);
            (double, double) On(double degrees) => (N(10) + N(40) * Math.Cos(degrees * Math.PI / 180), N(20) + N(40) * Math.Sin(degrees * Math.PI / 180));
            found.Add(new(pairs[i].Value, own.First(p => p.Code == 8).Value, pairs[i].Value switch { "LINE" => [(N(10), N(20)), (N(11), N(21))], "ARC" => [On(N(50)), On(N(51))], _ => [] }));
            i = next;
        }
        return [.. found];
    }
}
