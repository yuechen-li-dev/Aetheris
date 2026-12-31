using System.Text.Json;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.CLI;

internal static class SurfaceReviewCommand
{
    private const string Usage = "aetheris surface-review <file.firmament> [--surface Layout.Skin] [--panel Fender] [--svg sheet.svg] [--join U1 Other.Skin U0 [--reverse]] [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0) { stderr.WriteLine(Usage); return 1; }
        if (args[0] is "--help" or "-h") { stdout.WriteLine(Usage); return 0; }
        string? name = null, output = null, panelName = null;
        bool json = false, reverse = false;
        (string A,string Other,string B)? match = null;
        try
        {
            for (var i=1; i<args.Length; i++)
            {
                if (args[i] == "--json") json = true;
                else if (args[i] == "--join" && i+3 < args.Length) match = (args[++i],args[++i],args[++i]);
                else if (args[i] == "--reverse") reverse = true;
                else if (args[i] == "--panel" && i+1 < args.Length) panelName = args[++i];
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
            var panels = parse.Document.Panels ?? [];
            var selected = panelName == null ? null : panels.SingleOrDefault(p=>p.StableId=="panel:"+panelName)
                ?? throw new ArgumentException("Unknown panel "+panelName);
            if (selected != null && name == null)
                name = laws.SingleOrDefault(s=>ReferenceEquals(s.Source,selected.AuthoredPatch))?.Name;
            var law = name == null ? (laws.Count == 1 ? laws.Single() : null) : laws.SingleOrDefault(s => s.Name == name);
            if (law == null) throw new ArgumentException("Select one with --surface. Available surfaces: "+string.Join(", ",laws.Select(s => s.Name)));
            var consumers=panels.Where(p=>ReferenceEquals(p.AuthoredPatch,law.Source)).ToArray();
            if (selected!=null && !consumers.Contains(selected))
                throw new ArgumentException("The selected panel does not use this surface.");
            if (selected==null && consumers.Length>1 && consumers.Any(p=>p.Trim!=null))
                throw new ArgumentException("Choose a panel with --panel to review its own boundary.");
            selected ??= consumers.FirstOrDefault();
            var trim = selected?.Trim?.Evidence;
            if (trim is {RecessMm:>0} && match!=null)
                throw new ArgumentException("Join review compares master edges. Select the unrecessed surfaces explicitly.");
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
                var svg = SurfaceReviewSheet.Draw(law,review,laws,selected);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllText(output,svg);
            }
            if (json)
                stdout.WriteLine(JsonSerializer.Serialize(new { success = true, law.Name, law.Certificate, review, panel = selected?.StableId, trim, partner = match?.Other, reverse, boundary, svg = output },CliRunner.JsonOptions));
            else
            {
                stdout.WriteLine($"{law.Name}   {law.Certificate.ControlCountU} × {law.Certificate.ControlCountV} controls   {review.Samples} samples");
                stdout.WriteLine($"Peak deviation {review.PositionMm.Value:G6} mm   Normal {review.NormalDegrees.Value:G6}°   Reflection {review.ReflectionDegrees.Value:G6}°");
                stdout.WriteLine($"Curvature error {review.CurvatureErrorPerMm.Value:G6}/mm   Jump {review.CurvatureJumpPerMm.Value:G6}/mm");
                if (trim!=null)
                    stdout.WriteLine($"Trim {trim.Outline} across {trim.SplitSide}   {trim.Spans} spans   outline {trim.MaximumProjectionErrorMm:G5} mm   lift {trim.MaximumLiftErrorMm:G5} mm");
                if (trim is { GapMm: >0 }) stdout.WriteLine($"{trim.GapMode} panel gap {trim.GapMm:G6} mm");
                if (trim is { RecessMm: >0 }) stdout.WriteLine($"Normal recess {trim.RecessMm:G6} mm   peak sampled error {trim.MaximumRecessResidualMm:G5} mm   support review refers to the master");
                if (review.Opening is { } fill)
                {
                    stdout.WriteLine($"Opening {fill.Outline}   {fill.Layout}   {fill.Quads.Length} quads   {fill.FreeHeights} free heights   {fill.Fairing}");
                    foreach(var node in fill.InteriorVertices.Where(n=>n.Valence!=4))
                        stdout.WriteLine($"Extraordinary vertex ({node.Location.X:G6}, {node.Location.Y:G6}) mm   valence {node.Valence}");
                    foreach(var c in fill.Candidates)
                        stdout.WriteLine($"{c.Name}   guide peak {c.GuidePeakMm:G5} mm   utility {c.Utility:G5}   {c.Refusal}");
                    stdout.WriteLine($"{fill.Joins.Length} sampled G2 joins   peak ray jump {fill.Joins.Max(j=>j.ReflectionDegrees!.Value):G5}°");
                }
                if (review.Junction is { } junction)
                {
                    stdout.WriteLine($"Selected {junction.Selected} using {junction.GuideCount} interior guides. Deviations above refer to the constructed net.");
                    foreach(var c in junction.Candidates)
                        stdout.WriteLine($"{c.Name}   guide peak {c.GuidePeakMm:G5} mm   normal variation {c.NormalVariation:G5}/mm²   reflection variation {c.ReflectionVariation:G5}/mm²   utility {c.Utility:G5}   {c.Refusal}");
                    foreach(var (support,seam) in junction.Supports.Zip(junction.Rails))
                        stdout.WriteLine($"Rail {support} {seam.Axis}   reflection {seam.ReflectionDegrees!.Value:G5}°   {seam.Status}   gap {seam.GapMm.Value:G5} mm   normals {seam.NormalDegrees.Value:G5}°   curvature {seam.CurvatureJumpPerMm.Value:G5}/mm");
                }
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
