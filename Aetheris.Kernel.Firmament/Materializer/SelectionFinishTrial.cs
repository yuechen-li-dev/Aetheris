using System.Globalization;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>Whether a finish on a named Selection's edges (<c>leftBore.Entry</c>) builds, and why not when it does not.</summary>
public sealed record SelectionFinishAdmission(string Body, string Target, string Kind, bool Admitted, double? AdmittedSize, string? Code, string? Reason);

/// <summary>
/// The admission for a finish whose target is a Firmament Selection member, such as the entry loop of a keyed hole, is a
/// trial build of the real model, as for a picked edge (<see cref="SingleEdgeFinishTrial"/>): the finish is inserted in
/// the body the way an editor inserts it and the document is compiled, so the offer and the build cannot disagree.
/// </summary>
public static partial class SelectionFinishTrial
{
    /// <summary>The source with <c>EdgeFinish&lt;kind&gt;</c> on <paramref name="target"/> inserted in
    /// <paramref name="body"/>, or the edit's refusal.</summary>
    public static (string? Source, string? Error) Insert(string source, string body, string target, string kind, double sizeMm)
    {
        if (!SingleEdgeFinishTrial.Kinds.Contains(kind)) return (null, $"Unknown finish kind '{kind}'.");
        if (!TargetPattern().IsMatch(target)) return (null, $"SelectionFinishTargetInvalid: '{target}' is not a Selection member such as leftBore.Entry.");
        try
        {
            var outline = FirmamentLanguageOutlineService.Outline(source, "trial", "0");
            var node = outline.Nodes.FirstOrDefault(n => n.Name == body && n.Kind is not ("Modify" or "modify") && !n.Call);
            if (node is null) return (null, $"EdgeFinishBodyNotInDocument: The body '{body}' is not declared in this document.");
            var name = UniqueName(source, kind == "Fillet" ? "EntryRound" : "EntryChamfer");
            var size = sizeMm.ToString("0.######", CultureInfo.InvariantCulture) + "mm";
            var finish = $"EdgeFinish<{kind}> {name} {{ target: {target}; {(kind == "Fillet" ? "radius" : "distance")}: {size} }}";
            return (FirmamentLanguageEditService.Apply(source, "trial", "0", [new("insertFeature") { Node = node.Id, Source = finish, Name = name }]).Text, null);
        }
        catch (FirmamentLanguageEditException error) { return (null, $"{error.Code}: {error.Message}"); }
    }

    /// <summary>Build the model with the finish; null when it builds, else the first error.</summary>
    public static string? Try(string source, string? sourceDirectory, IReadOnlyDictionary<string, string>? resources,
        string body, string target, string kind, double sizeMm)
    {
        var (edited, error) = Insert(source, body, target, kind, sizeMm);
        if (edited is null) return error;
        KernelResult<FirmamentStepExportResult> build;
        try { build = FirmamentBuildAndExport.CompileSource(edited, sourceDirectory, resources); }
        catch (Exception exception) { return $"selection-finish-trial-exception: {exception.GetType().Name}: {exception.Message}"; }
        if (build.IsSuccess) return null;
        var first = build.Diagnostics.FirstOrDefault(d => d.Severity == Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error)
            ?? build.Diagnostics.FirstOrDefault();
        return first?.Message ?? "The model did not build.";
    }

    /// <summary>Admitted at the first of the edge-finish probe sizes that builds, else refused with the first refusal.</summary>
    public static SelectionFinishAdmission Admit(string source, string? sourceDirectory, IReadOnlyDictionary<string, string>? resources,
        string body, string target, string kind)
    {
        var first = Try(source, sourceDirectory, resources, body, target, kind, SingleEdgeFinishTrial.ProbeMm);
        if (first is null) return new(body, target, kind, true, SingleEdgeFinishTrial.ProbeMm, null, null);
        if (Try(source, sourceDirectory, resources, body, target, kind, SingleEdgeFinishTrial.FallbackProbeMm) is null)
            return new(body, target, kind, true, SingleEdgeFinishTrial.FallbackProbeMm, null, null);
        var code = SingleEdgeFinishTrial.Code(first);
        return new(body, target, kind, false, null, code, SingleEdgeFinishTrial.Explain(code, first, kind));
    }

    /// <summary>The sizes the finish builds at, from an admitted size (see <see cref="SingleEdgeFinishTrial.Range"/>).</summary>
    public static SingleEdgeFinishRange? Range(string source, string? sourceDirectory, IReadOnlyDictionary<string, string>? resources,
        string body, string target, string kind, double admittedMm, double resolutionMm = 0.01)
        => SingleEdgeFinishTrial.Search(size => Try(source, sourceDirectory, resources, body, target, kind, size) is null, admittedMm, resolutionMm);

    private static string UniqueName(string source, string stem)
    {
        var name = stem;
        for (var i = 2; Regex.IsMatch(source, $@"\b{name}\b", RegexOptions.CultureInvariant); i++) name = stem + i;
        return name;
    }

    [GeneratedRegex(@"^[A-Za-z_]\w*\.[A-Za-z_]\w*$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetPattern();
}
