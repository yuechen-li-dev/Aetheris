using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

internal sealed record SolidFitSource(string Name, string First, string Second, double? MinimumMm,
    double ToleranceMm, SemanticSourceSpan? Span, string? During);

public sealed record AssemblySolidFit(string Name, string First, string Second, string Requirement,
    double? MinimumMm, double ToleranceMm, string Status, SolidPairMeasurement? Measurement, SemanticSourceSpan? SourceSpan)
{
    public AssemblySweepEvidence? Sweep { get; init; }
}

/// <summary>Opt-in OCCT checks on solved occurrences. Hosts without a worker reject requested checks.</summary>
public static class AssemblyOpenCascade
{
    private static readonly AsyncLocal<Func<ISolidPairQuery>?> Factory = new();

    /// <summary>Install a trusted worker factory for this execution context. Only a measured build opens a session.</summary>
    public static IDisposable Use(Func<ISolidPairQuery> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var previous = Factory.Value;
        Factory.Value = factory;
        return new Scope(previous);
    }

    private sealed class Scope(Func<ISolidPairQuery>? previous) : IDisposable
    {
        public void Dispose() => Factory.Value = previous;
    }

    internal static IReadOnlyDictionary<string, IReadOnlyList<SolidFitSource>> Extract(DocumentSyntax document,
        ref string source, Func<FirmamentV2SourceSpan, SemanticSourceSpan?> map, List<AssemblyDiagnostic> diagnostics)
    {
        var found = new Dictionary<string, IReadOnlyList<SolidFitSource>>(StringComparer.Ordinal);
        if (!source.Contains("OpenCascade", StringComparison.Ordinal)) return found;
        var text = source.ToCharArray();
        var seen = new HashSet<FirmamentV2SourceSpan>();
        foreach (var owner in document.Statements.OfType<DeclarationSyntax>().Where(d =>
            d is { Type.Name.Text: "Assembly" or "Subassembly", Body: not null, Name: not null }))
        {
            var root = owner.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Occurrence)?.Name?.Text;
            var checks = new List<SolidFitSource>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var check in owner.Body.Statements.OfType<DeclarationSyntax>().Where(IsCheck))
            {
                seen.Add(check.Span);
                var span = map(check.Span) ?? map(owner.Span);
                var name = check.Name?.Text;
                if (FirmamentAssertionSyntax.IsNear(check) || string.IsNullOrEmpty(name) || !names.Add(name)
                    || check.Body is null || check.Initializer is not null)
                {
                    diagnostics.Add(new("assembly-occt-invalid", "Write Assert OpenCascade with a unique name and a field body.") { SourceSpan = span });
                    continue;
                }
                var errors = new List<string>();
                var fields = new FirmamentSyntaxFields(check, errors);
                var between = fields.Take("Between");
                var require = fields.Take("Require");
                var during = fields.Take("During");
                if (during is not (null or ReferenceSyntax))
                    errors.Add("Use during: MotionName to check a complete clip.");
                var tolerance = fields.Number("Tolerance", "mm", 0);
                fields.Complete();
                var paths = between is SequenceSyntax { Kind: SequenceKind.List, Items.Count: 2 } list
                    && list.Items.All(i => i.Name is null && i.Default is null)
                    ? list.Items.Select(i => AssemblyStackupSyntax.Path(i.Value)).Select(p =>
                        root != null && p != null && p.StartsWith(root + ".", StringComparison.Ordinal) ? p[(root.Length + 1)..] : p).ToArray() : [];
                var noOverlap = require is ReferenceSyntax { Name.Text: "noInterference" };
                var minimum = double.NaN;
                var clearance = require is BinarySyntax { Operator: BinaryOperator.GreaterEqual,
                    Left: ReferenceSyntax { Name.Text: "clearance" } } comparison
                    && FirmamentSyntaxValues.TryMeasure(comparison.Right, "mm", out minimum)
                    && double.IsFinite(minimum) && minimum >= 0;
                if (errors.Count > 0 || paths.Length != 2 || paths.Any(string.IsNullOrEmpty) || paths[0] == paths[1]
                    || !double.IsFinite(tolerance) || tolerance < 0 || !(noOverlap || clearance)
                    || (noOverlap || minimum == 0 ? tolerance != 0 : tolerance >= minimum))
                {
                    diagnostics.Add(new("assembly-occt-invalid", $"Assert OpenCascade '{name}' needs between: [PartA, PartB] and require: clearance >= 0.05mm or require: noInterference. " +
                        "Use two distinct occurrences. A length tolerance must be nonnegative and smaller than the positive minimum. " +
                        string.Join(" | ", errors)) { SourceSpan = span });
                    continue;
                }
                checks.Add(new(name, paths[0]!, paths[1]!, noOverlap ? null : minimum, tolerance, span,
                    (during as ReferenceSyntax)?.Name.Text));
                // The legacy tree reader must never interpret assertion fields as placement directives.
                for (var i = check.Span.Start; i < check.Span.Start + check.Span.Length; ++i)
                    if (text[i] is not ('\r' or '\n')) text[i] = ' ';
            }
            if (checks.Count > 0) found[owner.Name!.Text] = checks;
        }
        foreach (var misplaced in FirmamentSyntaxTraversal.Declarations(document).Where(d => IsCheck(d) && !seen.Contains(d.Span)))
            diagnostics.Add(new("assembly-occt-scope", "Put Assert OpenCascade directly inside the Assembly, outside the occurrence tree.")
                { SourceSpan = map(misplaced.Span) });
        source = new(text);
        return found;

        static bool IsCheck(DeclarationSyntax d) => d.Type.Name.Text == "OpenCascade" && FirmamentAssertionSyntax.IsAssertion(d);
    }

    internal static IReadOnlyList<AssemblySolidFit> Measure(AssemblyIr ir, AssemblyExecutedGeometry geometry,
        List<AssemblyDiagnostic> diagnostics, AssemblyIr? rest = null)
    {
        if (!ir.Instances.Any(i => i.SolidFits.Count != 0)) return [];
        var paths = ir.Instances.ToDictionary(i => i.Path.ToString(), StringComparer.Ordinal);
        var results = new List<AssemblySolidFit>();
        var cache = new Dictionary<(string, string, string?, double), SolidPairMeasurement>();
        ISolidPairQuery? session = null;
        try
        {
            foreach (var scope in ir.Instances)
            foreach (var check in scope.SolidFits)
            {
                var name = scope.ParentStableId is null ? check.Name : scope.Path + "." + check.Name;
                var left = scope.Path + "." + check.First;
                var right = scope.Path + "." + check.Second;
                var result = new AssemblySolidFit(name, left, right, check.MinimumMm.HasValue ? "clearance" : "noInterference",
                    check.MinimumMm, check.ToleranceMm, "Unresolved", null, check.Span);
                void Reject(string code, string message)
                {
                    var when = result.Sweep is { WitnessSeconds: double t } sweep && result.Status == "Failed"
                        ? FormattableString.Invariant($" during {sweep.Motion} at {t:G12} s") : "";
                    diagnostics.Add(new("assembly-occt-" + code, $"Assert OpenCascade '{name}' ({left}, {right}){when}: {message}")
                        { SourceSpan = check.Span });
                    results.Add(result);
                }
                if (!paths.TryGetValue(left, out var a) || !paths.TryGetValue(right, out var b)
                    || !geometry.InstanceBodies.TryGetValue(a.StableId, out var first)
                    || !geometry.InstanceBodies.TryGetValue(b.StableId, out var second))
                {
                    Reject("unresolved", "Select two placed solid Part occurrences. Check the occurrence paths and materialization diagnostics.");
                    continue;
                }
                if (Factory.Value is not { } open)
                {
                    Reject("unavailable", "This host has no OCCT provider. Validate with the Aetheris CLI and FreeCAD.");
                    continue;
                }
                SolidPairMeasurement measured;
                try
                {
                    SolidPairMeasurement Query(double time, BrepBody x, BrepBody y)
                    {
                        var key = (left, right, check.During, time);
                        if (cache.TryGetValue(key, out var known)) return known;
                        session ??= open();
                        var sample = session.Measure(x, y);
                        if (!double.IsFinite(sample.DistanceMm) || sample.DistanceMm < 0
                            || !double.IsFinite(sample.CommonVolumeMm3) || sample.CommonVolumeMm3 < 0
                            || sample.CommonVolumeMm3 == 0 && (sample.FirstWitness is null || sample.SecondWitness is null))
                            throw new InvalidDataException("Missing or invalid distance, witnesses or volume.");
                        cache.Add(key, sample);
                        return sample;
                    }
                    if (check.During is { } motion)
                    {
                        var sweep = AssemblyClearanceSweep.Check(rest ?? ir, geometry, a, b, motion,
                            check.MinimumMm ?? 0, check.ToleranceMm, Query);
                        result = result with { Sweep = sweep.Evidence, Measurement = sweep.Witness };
                        if (sweep.Error is { } error)
                        {
                            Reject("sweep-unresolved", error);
                            continue;
                        }
                        measured = sweep.Witness!;
                    }
                    else measured = Query(0, first, second);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    Reject("unavailable", $"Measurement unavailable. Check AETHERIS_FREECAD_PYTHON and the AP242 transfer. {ex.Message}");
                    continue;
                }
                result = result with { Measurement = measured, Status = "Failed" };
                if (measured.CommonVolumeMm3 > 0)
                    Reject("interference", FormattableString.Invariant($"Common volume {measured.CommonVolumeMm3:G9} mm³. Reduce the interfering feature or correct the placement."));
                else if (check.MinimumMm is double min && measured.DistanceMm + check.ToleranceMm < min)
                    Reject("clearance", FormattableString.Invariant($"Gap {measured.DistanceMm:G9} mm, required {min:G9} mm (tolerance {check.ToleranceMm:G6} mm). Increase the gap or correct the placement."));
                else results.Add(result with { Status = "Passed" });
            }
        }
        finally { session?.Dispose(); }
        return results;
    }
}
