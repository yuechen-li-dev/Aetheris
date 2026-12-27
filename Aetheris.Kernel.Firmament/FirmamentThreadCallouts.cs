using Aetheris.Kernel.Core.Brep;
using System.Globalization;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament;

/// <summary>A thread that is said and not modelled: <c>Pmi { Thread M8 { target: Shank; diameter: 8mm; pitch: 1.25mm; class: "6g" } }</c>.</summary>
public sealed record FirmamentThreadCallout(string Name, string Owner, string Body, IReadOnlyList<string> Selectors, double DiameterMm, double PitchMm, string? Class, string? Designation, double? LengthMm = null)
{
    /// <summary>As a drawing has it: M8 x 1.25 - 6g x 20.</summary>
    public string Text => (Designation ?? Size(DiameterMm, PitchMm)) + (Class is null ? "" : " - " + Class) + (LengthMm is { } full ? FormattableString.Invariant($" x {full:0.####}") : "");
    /// <summary>Whether a tolerance class is for a shank (6g, 5g6g, 2A) or for a hole (6H, 2B), or null when it is neither.</summary>
    internal static bool? IsForHole(string grade) => Regex.IsMatch(grade, @"^(\d[a-h](\d[a-h])?|[123]A)$") ? false : Regex.IsMatch(grade, @"^(\d[GH](\d[GH])?|[123]B)$") ? true : null;
    internal static string Size(double diameter, double pitch) => FormattableString.Invariant($"M{diameter:0.####} x {pitch:0.####}");
}

/// <summary>Checks a thread against the wall that it is on, and writes it into the part's STEP as a note on that wall.</summary>
internal static class FirmamentThreadCallouts
{
    internal static KernelResult<FirmamentStepExportResult> Apply(FirmamentStepExportResult export, IReadOnlyList<FirmamentThreadCallout> threads)
    {
        if (threads.Count == 0) return KernelResult<FirmamentStepExportResult>.Success(export);
        var errors = new List<KernelDiagnostic>(); var text = export.StepText;
        var shape = Regex.Match(text, @"(?<id>#\d+)=PRODUCT_DEFINITION_SHAPE\("); var representation = Regex.Match(text, @"=SHAPE_DEFINITION_REPRESENTATION\(#\d+,(?<id>#\d+)\)");
        var next = Regex.Matches(text, @"^#(\d+)=", RegexOptions.Multiline).Max(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)); var added = new System.Text.StringBuilder();
        string Add(string name, params string[] values) { added.Append(CultureInfo.InvariantCulture, $"#{++next}={name}({string.Join(',', values)});\n"); return "#" + next.ToString(CultureInfo.InvariantCulture); }
        foreach (var thread in threads)
        {
            var faces = Walls(thread, export);
            if (faces.Count == 0 || export.RuntimeBody is not { } body || export.RuntimeStepFaceEntities is not { } entities || !shape.Success || !representation.Success)
            { Error("target", $"Thread '{thread.Name}' is on {string.Join(", ", thread.Selectors)}, which names no wall." + AssemblyRegionPorts.Available(new("", "", thread.Body, [], null), export)); continue; }
            var wrong = false; var axes = new Dictionary<(double, double, double), (double Low, double High)>();
            foreach (var face in faces)
            {
                if (!body.TryGetFaceSurfaceGeometry(face, out var surface) || surface?.Cylinder is not { } wall) { Error("target", $"Thread '{thread.Name}' needs a round wall, and {string.Join(", ", thread.Selectors)} has a {surface?.Kind.ToString() ?? "face without a surface"}."); wrong = true; break; }
                // A wall may be several faces round one axis.
                var along = wall.Axis.ToVector(); var from = wall.Origin - Kernel.Core.Math.Point3D.Origin; var foot = from - along * from.Dot(along);
                var heights = body.GetEdges(face).SelectMany(e => body.GetVertices(e)).Select(v => body.TryGetVertexPoint(v, out var p) ? (p - Kernel.Core.Math.Point3D.Origin).Dot(along) : double.NaN).Where(double.IsFinite).DefaultIfEmpty(0).ToArray();
                var axis = (Math.Round(foot.X, 6) + 0.0, Math.Round(foot.Y, 6) + 0.0, Math.Round(foot.Z, 6) + 0.0); var known = axes.GetValueOrDefault(axis, (Low: double.MaxValue, High: double.MinValue));
                axes[axis] = (Math.Min(known.Low, heights.Min()), Math.Max(known.High, heights.Max()));
                var inside = body.Bindings.TryGetFaceBinding(face, out var binding) && !binding.Orientation.IsAlignedWithSurface;
                if (Fault(thread, 2 * wall.Radius, inside) is not { } fault) continue;
                Error("size", fault); wrong = true; break;
            }
            if (wrong) continue;
            if (thread.LengthMm is { } full && axes.Values.Min(w => w.High - w.Low) is var wallLength && full > wallLength + 1e-6)
            { Error("length", FormattableString.Invariant($"Thread '{thread.Name}' is {full:0.###} mm long, and its wall is {wallLength:0.###} mm long.")); continue; }
            var target = Step242TextWriter.String($"firmament-geometric-target:{thread.Name}");
            var note = Add("SHAPE_ASPECT", Step242TextWriter.String($"firmament-note:{thread.Name}"), Step242TextWriter.String($"semantic note target={thread.Name}"), shape.Groups["id"].Value, ".F.");
            Add("PROPERTY_DEFINITION", Step242TextWriter.String($"note:{thread.Name}"), Step242TextWriter.String((axes.Count > 1 ? axes.Count.ToString(CultureInfo.InvariantCulture) + "X " : "") + thread.Text), note);
            var aspect = Add("SHAPE_ASPECT", target, Step242TextWriter.String($"semantic geometry binding target={thread.Name}"), shape.Groups["id"].Value, ".T.");
            foreach (var face in faces) Add("GEOMETRIC_ITEM_SPECIFIC_USAGE", Step242TextWriter.String("firmament semantic target"), Step242TextWriter.String($"target={thread.Name}"), aspect, representation.Groups["id"].Value, "#" + entities[face].ToString(CultureInfo.InvariantCulture));
        }
        if (errors.Count > 0) return KernelResult<FirmamentStepExportResult>.Failure(errors);
        return KernelResult<FirmamentStepExportResult>.Success(export with { StepText = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal), added.ToString()) });

        void Error(string code, string message) => errors.Add(new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, $"firmament-thread-{code}: {message}", "FirmamentV2.Pmi"));
    }

    /// <summary>A shank is drawn at the major diameter, and a hole at that of its tap drill.</summary>
    private static string? Fault(FirmamentThreadCallout thread, double drawn, bool inside)
    {
        if (thread.Class is { } grade && FirmamentThreadCallout.IsForHole(grade) is var hole && hole != inside)
            return $"Thread '{thread.Name}' has class \"{grade}\", which is " + (hole is null ? "no tolerance class of a thread" : hole.Value ? "for a hole, and it is on a shank" : "for a shank, and it is in a hole") + (inside ? ". Write 6H, or 2B for an inch thread." : ". Write 6g, or 2A for an inch thread.");
        var basic = AssemblyFitLimits.Thread(thread.PitchMm); var (least, most) = (thread.DiameterMm - basic.MaximumMm, thread.DiameterMm - basic.MinimumMm);
        if (inside) return drawn >= least - 1e-6 && drawn <= most + 1e-6 ? null
            : FormattableString.Invariant($"Thread '{thread.Name}' is {thread.Text}, whose tap drill is {least:0.##} to {most:0.##} mm, and the hole is drawn at {drawn:0.###} mm.");
        return Math.Abs(drawn - thread.DiameterMm) <= 1e-6 ? null : FormattableString.Invariant($"Thread '{thread.Name}' is {thread.Text}, and the shank is drawn at {drawn:0.###} mm. Draw it at the major diameter.");
    }

    private static IReadOnlyList<FaceId> Walls(FirmamentThreadCallout thread, FirmamentStepExportResult export) => export.RuntimeCorrespondence is not { } known || export.RuntimeStepFaceEntities is not { } entities ? []
        : thread.Selectors.Select(s => AssemblyRegionPorts.Built(thread.Body, s, known).Where(f => entities.ContainsKey(f)
            // The drill point, the step and the recess of a hole have no thread.
            && !known.Descendants.Any(d => d.Face == f && d.Role is SemanticTopologyRole.HoleDrillPointFace or SemanticTopologyRole.HoleCounterboreWallFace or SemanticTopologyRole.HoleCounterboreShoulderFace or SemanticTopologyRole.HoleCountersinkWallFace)).ToArray()).ToArray() is var sets && sets.Any(s => s.Length == 0) ? []
        : sets.SelectMany(s => s).Distinct().OrderBy(f => f.Value).ToArray();
}
