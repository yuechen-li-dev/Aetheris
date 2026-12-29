using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Web.Runtime;

public static partial class Program
{
    /// <summary>The tones of a part and how each moves its surface, so that the page can sound a tap anywhere on it.</summary>
    private static object Ring(WebRequest request)
    {
        var source = StudySource(request);
        var family = PartFamily.Read(source);
        var member = family.Count == 0 ? null : request.Part is { } wanted ? family.FirstOrDefault(m => m.Name == wanted) ?? throw new WebRuntimeException("ring-part", $"This file has no part named {wanted}.") : family[0];
        var text = member?.Source ?? source;
        var compiled = FirmamentAnalysisCompiler.Compile(text, "study.firmament", resources: new Dictionary<string, FirmamentAnalysisResource>());
        if (!compiled.IsSuccess || compiled.Analysis is not { } analysis)
            throw new WebRuntimeException("fea-setup", string.Join("\n", compiled.Diagnostics.Where(d => d.Severity == AnalysisDiagnosticSeverity.Error).Select(d => d.Message).Distinct().Take(8)));
        if (analysis.Vibration is not { } settings) throw new WebRuntimeException("fea-setup", "Declare an Analysis Vibration to hear a part.");
        // One browser thread: fewer unknowns than the CLI allows, and every tone says how far it still moved.
        var result = VibrationStudy.Run(analysis, startingCells: 60, budget: 9_000);
        if (!result.Solved) throw new WebRuntimeException("fea-solve", string.Join("\n", result.Diagnostics.Select(d => d.Message).Distinct()));

        // Draw the part itself, without its Analysis. A Box is analysed from its corner and drawn from its centre.
        var blank = text.ToCharArray();
        foreach (var d in FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(text).Document).Where(FirmamentAnalysisSyntax.Is))
            for (var i = d.Span.Start; i < d.Span.Start + d.Span.Length; i++) if (blank[i] is not ('\r' or '\n')) blank[i] = ' ';
        var built = FirmamentBuildAndExport.CompileSource(new string(blank), null);
        var body = built.IsSuccess ? Step242Importer.ImportBody(built.Value.StepText) : throw new WebRuntimeException("ring-display", string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        if (!body.IsSuccess || BrepDisplayTessellator.Tessellate(body.Value) is not { IsSuccess: true } drawn) throw new WebRuntimeException("ring-display", "The part could not be drawn.");
        var (points, triangles) = FineSurface(drawn.Value.FacePatches.Select(f => (f.Positions, f.TriangleIndices)));
        var low = analysis.Body.ContinuumRegion.Bounds.Min;
        var shift = new Vector3D(1000 * low.X - points.Min(p => p.X), 1000 * low.Y - points.Min(p => p.Y), 1000 * low.Z - points.Min(p => p.Z));
        points = [.. points.Select(p => p + shift)];
        var moves = points.Select(result.ShapeAt).ToArray();
        var strike = settings.Strike is { } stated ? result.StrikeAt(stated.AtMillimetres, stated.Along) : result.NaturalStrike();
        static double Short(double v) => double.Parse(v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
        return new
        {
            analysis = analysis.Id, body = analysis.Body.Id, material = analysis.Materials[0].Id, massGrams = 1000 * result.MassKilograms, support = analysis.Constraints.Count == 0 ? "free" : "held",
            parts = family.Select(m => m.Name).ToArray(), part = member?.Name,
            tones = result.Tones.Select(t => { var (midi, cents) = MusicalNote.Nearest(t.Hertz); return new { t.Hertz, error = t.ErrorCents, note = MusicalNote.Name(midi), cents }; }).ToArray(),
            requirements = result.Checks.Select(c => new { c.Name, c.Text, verdict = c.Verdict.ToString(), c.Measured }).ToArray(),
            settings.LossFactor, settings.LossFactorAssumed, result.Unknowns,
            messages = compiled.Diagnostics.Concat(result.Diagnostics).Where(d => d.Severity == AnalysisDiagnosticSeverity.Warning).Select(d => d.Message).Distinct().ToArray(),
            positions = points.SelectMany(p => new[] { Short(p.X), Short(p.Y), Short(p.Z) }).ToArray(), indices = triangles,
            shapes = result.Tones.Select((_, mode) => moves.SelectMany(m => new[] { Short(m[mode].X), Short(m[mode].Y), Short(m[mode].Z) }).ToArray()).ToArray(),
            strike = new { at = new[] { strike.PositionMillimetres.X, strike.PositionMillimetres.Y, strike.PositionMillimetres.Z }, along = new[] { strike.Direction.X, strike.Direction.Y, strike.Direction.Z } },
            contact = StruckSound.ContactSeconds
        };
    }

    /// <summary>A flat face is drawn with as few triangles as it has corners, which cannot show it bend. Long edges are halved until none is; both sides of an edge halve it alike, so no gap opens.</summary>
    private static (Point3D[] Points, int[] Triangles) FineSurface(IEnumerable<(IReadOnlyList<Point3D> Positions, IReadOnlyList<int> Triangles)> faces)
    {
        var points = new List<Point3D>(); var known = new Dictionary<(long, long, long), int>();
        int Add(Point3D p)
        {
            var key = ((long)Math.Round(p.X * 1e4), (long)Math.Round(p.Y * 1e4), (long)Math.Round(p.Z * 1e4));
            if (!known.TryGetValue(key, out var id)) { known[key] = id = points.Count; points.Add(p); }
            return id;
        }
        var triangles = new List<(int A, int B, int C)>();
        foreach (var (positions, indices) in faces)
        {
            var ids = positions.Select(Add).ToArray();
            for (var i = 0; i + 2 < indices.Count; i += 3) triangles.Add((ids[indices[i]], ids[indices[i + 1]], ids[indices[i + 2]]));
        }
        var span = new Vector3D(points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y), points.Max(p => p.Z) - points.Min(p => p.Z)).Length;
        int? Half(int a, int b) => (points[a] - points[b]).Length <= span / 30 ? null : Add(points[a] + (points[b] - points[a]) / 2);
        for (var again = true; again;)
        {
            again = false; var next = new List<(int, int, int)>(triangles.Count);
            foreach (var t in triangles)
            {
                var (a, b, c) = t; var (ab, bc, ca) = (Half(a, b), Half(b, c), Half(c, a));
                if (ab is null && bc is null && ca is null) { if (a != b && b != c && c != a) next.Add(t); continue; }
                again = true;
                // Turn it until the first edge is a halved one and, of two, the second is the other.
                while (ab is null || bc is null && ca is not null) (a, b, c, ab, bc, ca) = (b, c, a, bc, ca, ab);
                if (bc is not { } q) next.AddRange([(a, ab.Value, c), (ab.Value, b, c)]);
                else if (ca is not { } r) next.AddRange([(ab.Value, b, q), (a, ab.Value, q), (a, q, c)]);
                else next.AddRange([(a, ab.Value, r), (ab.Value, b, q), (r, q, c), (ab.Value, q, r)]);
            }
            triangles = next;
        }
        return ([.. points], [.. triangles.SelectMany(t => new[] { t.A, t.B, t.C })]);
    }
}
