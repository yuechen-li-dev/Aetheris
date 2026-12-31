using System.Text.Json;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.CLI;

internal static class SurfaceReviewCommand
{
    private const string Usage = "aetheris surface-review <file.firmament> [--surface Layout.Skin] [--svg sheet.svg] [--join U1 Other.Skin U0 [--reverse]] [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0) { stderr.WriteLine(Usage); return 1; }
        if (args[0] is "--help" or "-h") { stdout.WriteLine(Usage); return 0; }
        string? name = null, output = null;
        bool json = false, reverse = false;
        (string A,string Other,string B)? match = null;
        try
        {
            for (var i=1; i<args.Length; i++)
            {
                if (args[i] == "--json") json = true;
                else if (args[i] == "--join" && i+3 < args.Length) match = (args[++i],args[++i],args[++i]);
                else if (args[i] == "--reverse") reverse = true;
                else if (args[i] == "--surface" && i+1 < args.Length) name = args[++i];
                else if (args[i] == "--svg" && i+1 < args.Length) output = Path.GetFullPath(args[++i]);
                else throw new ArgumentException(Usage);
            }
            var path = Path.GetFullPath(args[0]);
            if (output != null && (!output.EndsWith(".svg",StringComparison.OrdinalIgnoreCase)
                || output.Equals(path,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Choose a separate .svg file for the review sheet.");
            var parse = FirmamentV2Parser.Parse(File.ReadAllText(path),Path.GetDirectoryName(path));
            if (!parse.IsSuccess) throw new ArgumentException(string.Join(Environment.NewLine,parse.SyntaxDiagnostics.Count > 0
                ? parse.SyntaxDiagnostics.Select(d => d.Message) : parse.Diagnostics));
            var laws = parse.Document!.StaticAuthoring?.EquationSurfaces ?? [];
            if (laws.Count == 0) throw new ArgumentException("Declare an equation Surface in a Concept Struct before reviewing it.");
            var law = name == null ? (laws.Count == 1 ? laws.Single() : null) : laws.SingleOrDefault(s => s.Name == name);
            if (law == null) throw new ArgumentException("Select one with --surface. Available surfaces: "+string.Join(", ",laws.Select(s => s.Name)));
            var review = SurfaceReview.Measure(law.Construction);
            SurfaceJoin? boundary = null;
            if (match is { } pair)
            {
                var other = laws.SingleOrDefault(s => s.Name == pair.Other)
                    ?? throw new ArgumentException("Unknown partner surface "+pair.Other);
                boundary = SurfaceReview.CompareEdges(law.Construction.Support.BSplineSurfaceWithKnots!,pair.A,
                    other.Construction.Support.BSplineSurfaceWithKnots!,pair.B,reverse);
            }
            else if (reverse) throw new ArgumentException("--reverse requires a --join edge pair.");
            if (output != null)
            {
                var svg = SurfaceReviewSheet.Draw(law,review,laws);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllText(output,svg);
            }
            if (json)
                stdout.WriteLine(JsonSerializer.Serialize(new { success = true, law.Name, law.Certificate, review, partner = match?.Other, reverse, boundary, svg = output },CliRunner.JsonOptions));
            else
            {
                stdout.WriteLine($"{law.Name}   {law.Certificate.ControlCountU} × {law.Certificate.ControlCountV} controls   {review.Samples} samples");
                stdout.WriteLine($"Peak deviation {review.PositionMm.Value:G6} mm   Normal {review.NormalDegrees.Value:G6}°   Reflection {review.ReflectionDegrees.Value:G6}°");
                stdout.WriteLine($"Curvature error {review.CurvatureErrorPerMm.Value:G6}/mm   Jump {review.CurvatureJumpPerMm.Value:G6}/mm");
                if (review.Blend is { } blend)
                {
                    stdout.WriteLine("Fit errors refer to the boundary construction on realized supports.");
                    foreach (var (rail,seam) in new[]{(blend.Start,blend.StartJoin),(blend.End,blend.EndJoin)})
                        stdout.WriteLine($"Rail {rail}   {seam.Status}   gap {seam.GapMm.Value:G5} mm   normals {seam.NormalDegrees.Value:G5}°   curvature {seam.CurvatureJumpPerMm.Value:G5}/mm");
                }
                foreach (var join in review.Joins)
                    stdout.WriteLine($"{join.Axis} = {join.Knot:G6}   {join.Status}   gap {join.GapMm.Value:G5} mm   normals {join.NormalDegrees.Value:G5}°   curvature {join.CurvatureJumpPerMm.Value:G5}/mm");
                if (boundary != null)
                    stdout.WriteLine($"Join to {match?.Other} ({boundary.Axis})   {boundary.Status}   gap {boundary.GapMm.Value:G5} mm   normals {boundary.NormalDegrees.Value:G5}°   curvature {boundary.CurvatureJumpPerMm.Value:G5}/mm");
                stdout.WriteLine(review.Evidence);
                if (output != null) stdout.WriteLine(output);
            }
            return 0;
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or ArithmeticException or UnauthorizedAccessException)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { success = false, error = e.Message },CliRunner.JsonOptions));
            else stderr.WriteLine(e.Message);
            return 1;
        }
    }
}
