using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aetheris.Kernel.Firmament.Decompile;

namespace Aetheris.CLI;

/// <summary><c>aetheris decompile part.step</c>: the landmarks of an imported part as Concept Structs, and how much of them a rebuild covers.</summary>
internal static class DecompileCommand
{
    private const string Usage = "Usage: aetheris decompile <part.step> [--out <landmarks.firmament>] | aetheris decompile <part.step> --against <rebuild.step|.firmament> [--tolerance <mm>] [--json]";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions json)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            CommandHelp.Write(stdout, Usage, "Experimental. Write the outlines, levels, holes and rounds of an imported part as Concept Structs to model against. With --against, list what a rebuild still lacks, one landmark at a time.", "aetheris decompile housing.step --out housing-landmarks.firmament");
            return args.Length == 0 ? 1 : 0;
        }
        string? file = null, output = null, against = null; var tolerance = .02; var asJson = false;
        for (var i = 0; i < args.Length; i++)
            switch (args[i])
            {
                case "--json": asJson = true; break;
                case "--out" when i + 1 < args.Length: output = args[++i]; break;
                case "--against" when i + 1 < args.Length: against = args[++i]; break;
                case "--tolerance" when i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && t > 0 && double.IsFinite(t): tolerance = t; i++; break;
                default:
                    if (args[i].StartsWith('-') || file is not null) { stderr.WriteLine($"Unknown option or missing value: '{args[i]}'."); stderr.WriteLine(Usage); return 1; }
                    file = args[i]; break;
            }
        if (file is null || against is not null && output is not null) { stderr.WriteLine(file is null ? "Name a part." : "--out writes landmarks and --against checks a rebuild. Use one of them."); stderr.WriteLine(Usage); return 1; }
        if (PartInput.Load(file, stderr) is not { } source) return 1;
        if (PartLandmarks.Read(source.Body) is not { } landmarks) { stderr.WriteLine("decompile-part-unreadable: The part could not be meshed, so nothing was read."); return 1; }
        if (against is not null)
        {
            if (PartInput.Load(against, stderr) is not { } rebuild) return 1;
            if (LandmarkCheck.Run(landmarks, rebuild.Body, tolerance) is not { } report) { stderr.WriteLine("decompile-rebuild-unreadable: The rebuild could not be meshed, so nothing was compared."); return 1; }
            if (asJson)
                stdout.WriteLine(JsonSerializer.Serialize(new
                {
                    success = true, report.Tolerance, report.SourceCovered, report.RebuildCovered,
                    landmarks = report.Landmarks.Select(s => new { s.Landmark, s.Share, s.Area, openFaces = s.Faces.Count(f => f.Covered < .999), faces = s.Faces.Count }),
                    extra = report.Extra.Select(e => new { at = new[] { e.At.X, e.At.Y, e.At.Z }, e.Area })
                }, json));
            else stdout.Write(LandmarkCheck.Write(report));
            return 0;
        }
        var text = LandmarkWriter.Write(landmarks, Path.GetFileName(file), source.Body.Topology.Faces.Count());
        var summary = $"{source.Body.Topology.Faces.Count()} faces, {landmarks.Blocks.Count} outlines, {landmarks.Holes.Count} hole types, {landmarks.Unexplained.Count} faces not explained";
        if (output is not null) { File.WriteAllText(output, text); stdout.WriteLine(asJson ? JsonSerializer.Serialize(new { success = true, output, unexplained = landmarks.Unexplained.Count }, json) : $"Wrote {output}: {summary}."); }
        else if (asJson) stdout.WriteLine(JsonSerializer.Serialize(new { success = true, landmarks = text, unexplained = landmarks.Unexplained.Count }, json));
        else stdout.Write(text);
        return 0;
    }
}
