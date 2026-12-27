using System.Text.Json;
using Aetheris.CLI;

namespace Aetheris.CLI.Tests;

public sealed class AssemblyRouteCliTests
{
    private const string Room = """
        Use Standard.Piping;
        Assembly Top {
            Concept Struct lines { Path3 Main { from: A.Port to: Point3(600mm, 300mm, 120mm) } }
            <Assembly Top>
                <Part A = EquipmentBlock<width: 200mm, depth: 200mm, height: 250mm, port: 120mm>> Placement { from: Origin; to: World } </Part>
                <Assembly Run = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Main } </Assembly>
            </Assembly>
        }
        """;

    [Fact]
    public void RouteWritesTheCornersIntoTheFile()
    {
        var file = Path.Combine(Path.GetTempPath(), "route-" + Guid.NewGuid().ToString("N") + ".firmament");
        try
        {
            File.WriteAllText(file, Room);
            var dry = Run("asm", "route", file, "lines.Main", "--clearance", "1cm", "--dry-run", "--json"); Assert.Equal(0, dry.Exit);
            using var report = JsonDocument.Parse(dry.Out); Assert.False(report.RootElement.GetProperty("written").GetBoolean());
            Assert.Equal(10, report.RootElement.GetProperty("clearanceMm").GetDouble()); Assert.Equal(Room, File.ReadAllText(file));

            var route = Run("asm", "route", file, "lines.Main", "--clearance", "10mm"); Assert.Equal(0, route.Exit); Assert.Contains("Written to", route.Out);
            Assert.Equal(Room.Replace("from: A.Port to:", "from: A.Port " + report.RootElement.GetProperty("corners").EnumerateArray().Single().GetString() + " to:", StringComparison.Ordinal), File.ReadAllText(file));

            var none = Run("asm", "route", file, "lines.Main"); Assert.Equal(1, none.Exit); Assert.Contains("Add --clearance", none.Error);
            var bad = Run("asm", "route", file, "lines.Main", "--clearance", "10"); Assert.Equal(1, bad.Exit); Assert.Contains("'10' is not a length", bad.Error);
        }
        finally { File.Delete(file); }
    }

    private static (int Exit, string Out, string Error) Run(params string[] args) { using var o = new StringWriter(); using var e = new StringWriter(); var exit = CliRunner.Run(args, o, e); return (exit, o.ToString(), e.ToString()); }
}
