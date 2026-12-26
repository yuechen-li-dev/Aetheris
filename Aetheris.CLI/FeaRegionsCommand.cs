using System.Text.Json;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.CLI;

/// <summary>Lists the faces of a STEP part with what can be measured of each, and the line that names it.</summary>
internal static class FeaRegionsCommand
{
    internal const string Usage = "Usage: aetheris fea regions <part.step> [--kind planar|cylindrical|other] [--import-tolerance <mm>] [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        string? input = null, kind = null; var tolerance = .001; var json = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--json") json = true;
            else if (args[i] == "--kind" && i + 1 < args.Length && args[i + 1].ToLowerInvariant() is "planar" or "cylindrical" or "other") kind = args[++i].ToLowerInvariant();
            else if (args[i] == "--import-tolerance" && i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out tolerance) && tolerance is > 0 and <= .1) i++;
            else if (input is null && !args[i].StartsWith('-')) input = Path.GetFullPath(args[i]);
            else { stderr.WriteLine(Usage); return 1; }
        }
        if (input is null) { stderr.WriteLine(Usage); return 1; }
        int Fail(string code, string message)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "fea regions", success = false, input, diagnostics = new[] { new { code, severity = "Error", message } } }, options));
            else stderr.WriteLine(message);
            return 1;
        }
        if (!File.Exists(input)) return Fail("step-file-missing", $"STEP file was not found: {input}");
        var imported = Step242Importer.ImportBody(File.ReadAllText(input), new ImportPolicy(PreferredLane: ImportLaneKind.ExactBRep, PcurveQualificationToleranceMillimetres: tolerance));
        if (!imported.IsSuccess || imported.Value is null) return Fail("step-import-failed", string.Join("; ", imported.Diagnostics.Select(d => d.Message)));
        var all = ImportedFaceMeasurement.All(imported.Value);
        var shown = all.Where(f => f.StepEntity is not null && (kind is null || (f.Kind is "Planar" or "Cylindrical" ? f.Kind.ToLowerInvariant() : "other") == kind)).OrderByDescending(f => f.Area ?? 0).ThenBy(f => f.Face.Value)
            .Select(f => (Face: f, Line: f.Area is null ? null : f.Declaration("Face" + f.StepEntity![1..], all))).ToArray();
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                command = "fea regions", success = true, input, faces = shown.Select(s => new
                {
                    stepEntity = s.Face.StepEntity, kind = s.Face.Kind, areaSquareMillimetres = s.Face.Area, radiusMillimetres = s.Face.Radius, normal = s.Face.Normal is { } n ? Array(n.X, n.Y, n.Z) : null,
                    axis = s.Face.Axis is { } a ? Array(a.X, a.Y, a.Z) : null, centerMillimetres = s.Face.Center is { } c ? Array(c.X, c.Y, c.Z) : null, declaration = s.Line,
                }),
            }, options));
            return 0;
        }
        stdout.WriteLine($"{shown.Length} of {all.Count} faces, largest first. Rename the ones you need and put them in Recognize <InlineStep name> {{ ... }}.");
        foreach (var (face, line) in shown) stdout.WriteLine(line ?? $"// {face.StepEntity} {face.Kind}: its area could not be measured.");
        return 0;
        static double[] Array(double x, double y, double z) => [x, y, z];
    }
}
