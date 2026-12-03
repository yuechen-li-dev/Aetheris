using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

internal static class OpenGrooveRoute
{
    internal const string Code = "firmament-open-groove";
    internal sealed record Channel(string Name, string Operation, LineArcLineSegment2D Line, double Radius,
        double Depth, FirmamentV2SourceSpan Span);
    internal sealed record Drill(string Name, ConstructionPlane Frame, (double X, double Y) Center, double Radius, FirmamentV2SourceSpan Span);
    internal sealed record Request(string Source, string Host, IReadOnlyList<Channel> Channels, IReadOnlyList<Drill> Drills)
    {
        internal IEnumerable<FirmamentFeatureReceipt> Receipts =>
            Channels.Select(channel => new FirmamentFeatureReceipt(Host, "Groove", channel.Name))
                .Concat(Drills.Select(drill => new FirmamentFeatureReceipt(Host, "Hole", drill.Name)));

        internal KernelResult<BrepBody> Apply(BrepBody body, PrismaticProfileCompositionFeature feature,
            SemanticTopologyCorrespondence? correspondence)
        {
            if (Host != feature.Name || DraftedSectionStack.HasVaryingSections(feature) || feature.Roof is not null
                || !feature.Placement.TryResolveConstructionPlane(out var frame, out _) || frame is null)
                return Fail<BrepBody>("Use a constant-section Compose.", Channels[0].Span);
            // Resolve the named caps before any groove divides a cap in two.
            var caps = FirmamentBuildAndExport.ComposeOperationCapFaces(feature, body, correspondence);
            var editedCaps = new HashSet<int>();
            var walls = new List<(FaceId Left, FaceId Right)>();
            var span = Channels[0].Span;
            try
            {
                foreach (var channel in Channels)
                {
                    span = channel.Span;
                    var stock = feature.Operations.Where(op => op.Name == channel.Operation && op.Intent == PrismaticProfileIntent.Add).ToArray();
                    if (stock is not [var add] || add.To - add.From <= channel.Depth)
                        return Fail<BrepBody>("Use an Add thicker than the groove depth.", span);
                    if (caps.GetValueOrDefault($"face({channel.Operation}.Bottom)") is not [var support] || !editedCaps.Add(support))
                        return Fail<BrepBody>("Each groove must target a distinct Add bottom that resolves to one planar face.", span);
                    var groove = BrepOpenBullNoseGroove.Cut(body, new(support), frame.ToWorld(channel.Line.Start, add.From),
                        frame.ToWorld(channel.Line.End, add.From), channel.Radius, channel.Depth);
                    body = groove.Body;
                    walls.Add((groove.LeftWall, groove.RightWall));
                }
                foreach (var drill in Drills)
                {
                    span = drill.Span;
                    body = BrepOpenBullNoseGroove.CrossDrill(body, walls, drill.Frame.ToWorld(drill.Center), drill.Frame.AxisZ, drill.Radius);
                }
                return KernelResult<BrepBody>.Success(body);
            }
            catch (ArgumentException error)
            {
                return Fail<BrepBody>(error.Message, span);
            }
        }
    }

    internal static KernelResult<Request?> Bind(string source)
    {
        if (!source.Contains("Groove", StringComparison.Ordinal) || !source.Contains("Open", StringComparison.Ordinal))
            return KernelResult<Request?>.Success(null);
        var declarations = FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).ToArray();
        var grooves = declarations.Where(d => d.Type.Name.Text == "Groove" && Read(d, "Ends") == "Open").ToArray();
        if (grooves.Length == 0) return KernelResult<Request?>.Success(null);
        var owners = declarations.Where(d => d.Type.Name.Text == "Modify" && d.Body is { } body && grooves.All(body.Statements.Contains)).ToArray();
        if (owners is not [var owner] || owner.Name is null ||
            !declarations.Any(d => d.Type.Name.Text == "Compose" && d.Name?.Text == owner.Name.Text))
            return Fail<Request?>("Place the open grooves together in Modify targeting a Compose.");

        var values = new FirmamentCompileTimeValues(source);
        var scalarDiagnostics = new List<string>();
        values.BindExpandedScalars(source, scalarDiagnostics);
        if (values.Diagnostics.Any(diagnostic => diagnostic.Severity is "error" or "fatal"))
            return Fail<Request?>(string.Join(" | ", values.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var construction = ProfileAuthoringParser.InspectConstruction(source, values);
        var channels = new List<Channel>();
        foreach (var groove in grooves)
        {
            var channel = BindChannel(groove, declarations, construction.Guides, values);
            if (!channel.IsSuccess) return KernelResult<Request?>.Failure(channel.Diagnostics);
            channels.Add(channel.Value);
        }
        var drillDeclarations = owner.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Hole" &&
            Read(d, "End") == "ThroughAll" && Read(d, "From") is not null).ToArray();
        var drills = new List<Drill>();
        foreach (var hole in drillDeclarations)
        {
            var drill = BindDrill(hole, source, values);
            if (!drill.IsSuccess) return KernelResult<Request?>.Failure(drill.Diagnostics);
            drills.Add(drill.Value);
        }

        var removed = grooves.Concat(drillDeclarations).ToArray();
        var spans = owner.Body.Statements.Count == removed.Length ? [owner.Span] : removed.Select(d => d.Span).ToArray();
        var stripped = source.ToCharArray();
        foreach (var span in spans)
            for (var i = span.Start; i < span.Start + span.Length; i++)
                if (stripped[i] is not ('\r' or '\n')) stripped[i] = ' ';
        return KernelResult<Request?>.Success(new(new string(stripped), owner.Name.Text, channels, drills));
    }

    private static KernelResult<Channel> BindChannel(DeclarationSyntax groove, DeclarationSyntax[] declarations,
        IReadOnlyDictionary<string, LineArcProfileCurve2D> guides, FirmamentCompileTimeValues values)
    {
        if (groove.Name is null || Variant(groove) != "BullNose" || groove.Modifiers.Count != 0)
            return Fail<Channel>("Use a named Groove<BullNose> with ends: Open.", groove.Span);
        var errors = new List<string>();
        var fields = new FirmamentSyntaxFields(groove, errors, bind: values.NominalExpression);
        var on = fields.Take("On") is CallSyntax { Target: ReferenceSyntax { Name.Text: "face" }, Arguments.Count: 1 } call
            ? FirmamentSyntaxValues.Reference(call.Arguments[0].Value) : null;
        var path = fields.Reference("Path");
        var width = fields.Number("Width", "mm");
        var radius = fields.Number("CornerRadius", "mm");
        var depth = fields.Number("Depth", "mm");
        _ = fields.Take("Ends");
        fields.Complete();
        if (errors.Count > 0) return Fail<Channel>(string.Join(" | ", errors), groove.Span);
        if (on?.Split('.') is not [var operation, "Bottom"] || path?.Split('.') is not [var layout, var guide]
            || !(double.Abs(width - 2 * radius) < 1e-7) || !(depth > radius && radius > 0))
            return Fail<Channel>("Use face(Add.Bottom), a Concept Struct Line2, width twice cornerRadius, and depth greater than cornerRadius.", groove.Span);
        var layouts = declarations.Where(d => d.Type.Name.Text == "Struct" && d.Name?.Text == layout
            && d.Modifiers.Any(m => m.Name.Text == "Concept")).ToArray();
        if (layouts is not [var guideOwner]
            || guideOwner.Clauses.Any(c => c.Kind != ClauseKind.On || FirmamentSyntaxValues.Reference(c.Value) != "XY")
            || guideOwner.Body?.Statements.OfType<DeclarationSyntax>().Count(d => d.Type.Name.Text == "Line2" && d.Name?.Text == guide) != 1
            || declarations.Count(d => d.Type.Name.Text == "Line2" && d.Name?.Text == guide) != 1)
            return Fail<Channel>("The path must identify one unambiguous Line2 in a Concept Struct on XY.", groove.Span);
        if ((guides.GetValueOrDefault(path!) ?? guides.GetValueOrDefault(guide)) is not LineArcLineSegment2D line)
            return Fail<Channel>("The named Line2 could not be resolved.", groove.Span);
        return KernelResult<Channel>.Success(new(groove.Name.Text, operation, line, radius, depth, groove.Span));
    }

    private static KernelResult<Drill> BindDrill(DeclarationSyntax hole, string source, FirmamentCompileTimeValues values)
    {
        if (hole.Name is null || Variant(hole) != "Shaft" || hole.Modifiers.Count != 0)
            return Fail<Drill>("Use a named Hole<Shaft> from a construction plane for the interrupted drill.", hole.Span);
        var errors = new List<string>();
        var fields = new FirmamentSyntaxFields(hole, errors, bind: values.NominalExpression);
        var from = fields.Reference("From");
        var center = fields.Vector("Center", "mm", out var uv) && uv.Length == 2;
        var diameter = fields.Number("Diameter", "mm");
        _ = fields.Take("End");
        fields.Complete();
        if (errors.Count > 0) return Fail<Drill>(string.Join(" | ", errors), hole.Span);
        if (from is null || !center || !(diameter > 0))
            return Fail<Drill>("The drill needs from, center, and a positive diameter.", hole.Span);
        if (!ConceptIrResolver.TryResolveConstructionPlane(source, from, out var entry, out var problem, values))
            return Fail<Drill>(problem ?? "The drill construction plane could not be resolved.", hole.Span);
        return KernelResult<Drill>.Success(new(hole.Name.Text, entry!, (uv[0], uv[1]), diameter / 2, hole.Span));
    }

    private static string? Read(DeclarationSyntax declaration, string field) =>
        declaration.Body?.Statements.OfType<FieldSyntax>()
            .Where(f => FirmamentSyntaxFields.SameField(f.Name.Text, field))
            .Select(f => FirmamentSyntaxValues.Reference(f.Value)).FirstOrDefault();

    private static string? Variant(DeclarationSyntax declaration) => declaration.Type.Arguments is [var arg]
        ? FirmamentSyntaxValues.Reference(arg.Value) : null;

    private static KernelResult<T> Fail<T>(string message, FirmamentV2SourceSpan? span = null) => KernelResult<T>.Failure([
        new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, Code + "-invalid: " + message, "FirmamentV2.OpenGroove")
        { SourceSpan = span is { } location ? new(location.Start, location.Length) : null }]);
}
