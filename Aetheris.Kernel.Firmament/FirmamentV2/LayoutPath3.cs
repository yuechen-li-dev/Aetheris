using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// A point of a path. Without a port it is three lengths, which may use a port's place, as <c>Pump.Discharge.X</c>. With a port and
/// lengths it is measured in the port's frame, as <c>Neck.Nut.At(1mm, 2mm, 0mm)</c>. With a port alone it is the port, and the path
/// must leave or arrive along its Z.
/// </summary>
public sealed record Path3Place(string? Port, IReadOnlyList<string> Coordinates)
{
    internal bool IsPort => Port is not null && Coordinates.Count == 0;
}

/// <param name="Until">The far end of the stretch that a Follow keeps to. Null for a Corner.</param>
public sealed record Path3StepSource(string Name, Path3Place At, Path3Place? Until, double? RadiusMm);

/// <summary>A named place on the straight between two steps. It bends nothing.</summary>
/// <param name="Leg">How many steps come before it.</param>
/// <param name="Before">Measured back from the step after it, and not on from the one before it.</param>
public sealed record Path3StationSource(string Name, int Leg, double DistanceMm, bool Before);

public sealed record Path3Source(Path3Place From, IReadOnlyList<Path3StepSource> Steps, Path3Place To)
{
    public IReadOnlyList<Path3StationSource> Stations { get; init; } = [];

    /// <summary>Where a station is, and which way the path goes there.</summary>
    internal static (Point3D At, Vector3D Travel)? Locate(Path3Geometry path, Path3StationSource station, out string? why)
    {
        why = null; var before = station.Leg == 0 ? null : path.Steps[station.Leg - 1]; var after = station.Leg == path.Steps.Count ? null : path.Steps[station.Leg];
        if ((before?.Until is not null ? before : after?.Until is not null ? after : null) is { } follow)
        { why = $"'{station.Name}' stands next to '{follow.Name}', and where a Follow's bends begin is not a place to measure from. Put a Corner between them."; return null; }
        Point3D a = before?.At ?? path.From, b = after?.At ?? path.To; var leg = b - a;
        if (station.DistanceMm > leg.Length + 1e-9) { why = FormattableString.Invariant($"'{station.Name}' is {station.DistanceMm:0.###} mm {(station.Before ? "before" : "after")} '{(station.Before ? after?.Name ?? "to" : before?.Name ?? "from")}', and it is only {leg.Length:0.###} mm from '{before?.Name ?? "from"}' to '{after?.Name ?? "to"}'."); return null; }
        var travel = leg / leg.Length; return (station.Before ? b - travel * station.DistanceMm : a + travel * station.DistanceMm, travel);
    }

    /// <summary>The path in the frame that <paramref name="ports"/> gives its ports in. Where nothing is placed there are no ports.</summary>
    internal Path3Geometry? Evaluate(Func<string, Transform3D?>? ports, out string? why)
    {
        string? reason = null;
        Transform3D? Port(string name)
        {
            var frame = ports?.Invoke(name);
            if (frame is null) reason ??= ports is null ? $"'{name}' is not a point of the layout. A path may name a port of a part only in an Assembly, on a part that stands along it."
                : $"'{name}' is neither a point of the layout nor a published frame of a placed part.";
            return frame;
        }
        Point3D? At(Path3Place place)
        {
            if (place.IsPort) return Port(place.Port!)?.Apply(Point3D.Origin);
            var v = new double[3];
            for (var i = 0; i < 3; i++)
            {
                var bound = new Places(Port).Expression(FirmamentSyntaxParser.ParseExpression(place.Coordinates[i]).Expression!);
                if (reason is not null) return null;
                if (!FirmamentSyntaxValues.TryMeasure(bound, "mm", out v[i]) || !double.IsFinite(v[i])) { reason = $"'{place.Coordinates[i]}' is not a length."; return null; }
            }
            var point = new Point3D(v[0], v[1], v[2]);
            return place.Port is { } on ? Port(on)?.Apply(point) : point;
        }
        var from = At(From); var steps = new List<Path3Step>();
        foreach (var step in Steps) if (At(step.At) is { } at) steps.Add(new(step.Name, at, step.Until is { } until ? At(until) : null, step.RadiusMm));
        var to = At(To); why = reason;
        return reason is null ? new(from!.Value, steps, to!.Value) : null;
    }

    private sealed class Places(Func<string, Transform3D?> port) : FirmamentSyntaxRewriter
    {
        internal override ExpressionSyntax Expression(ExpressionSyntax e)
        {
            if (e is not MemberSyntax { Member.Text: "X" or "Y" or "Z" } member || FirmamentSyntaxValues.Reference(member.Target) is not { } name) return base.Expression(e);
            if (port(name)?.Apply(Point3D.Origin) is not { } p) return e;
            return LayoutPath3.Millimetres(member.Member.Text switch { "X" => p.X, "Y" => p.Y, _ => p.Z }, e.Span);
        }
    }
}

/// <summary>Reads <c>Path3 Supply { from: ... Corner Out { at: ... } Follow Tray { along: ... } to: ... }</c> of a Concept Struct.</summary>
internal static class LayoutPath3
{
    internal static ExpressionSyntax Millimetres(double value, FirmamentV2SourceSpan span) =>
        FirmamentSyntaxParser.ParseExpression("(" + value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture) + "mm)").Expression! with { Span = span };

    internal static DeclarationSyntax? Layout(DocumentSyntax document, string name) => FirmamentSyntaxTraversal.Declarations(document)
        .FirstOrDefault(d => d is { Type.Name.Text: "Struct", Body: not null } && d.Name?.Text == name && d.Modifiers.Any(m => m.Name.Text == "Concept"));

    internal static (DeclarationSyntax Layout, DeclarationSyntax Path)? Find(DocumentSyntax document, string reference) =>
        reference.Split('.') is [var owner, var member] && Layout(document, owner) is { } layout && Member(layout, "Path3", member) is { } path ? (layout, path) : null;

    private static DeclarationSyntax? Member(DeclarationSyntax layout, string type, string name) =>
        layout.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == type && d.Name?.Text == name);

    /// <param name="layouts">Finds a Concept Struct by its name.</param>
    /// <param name="bind">Puts compile-time values in place of their names.</param>
    internal static Path3Source? Read(DeclarationSyntax path, DeclarationSyntax home, Func<string, DeclarationSyntax?> layouts, Func<ExpressionSyntax, ExpressionSyntax>? bind,
        out string? why, out FirmamentV2SourceSpan where)
    {
        string? reason = null; var at = path.Span; Path3Place? from = null, to = null; var steps = new List<Path3StepSource>(); var stations = new List<Path3StationSource>();
        void Refuse(string message, FirmamentV2SourceSpan span) { if (reason is null) (reason, at) = (message, span); }
        if (path.Body is null) Refuse("it needs a body with from and to.", path.Span);
        foreach (var statement in path.Body?.Statements ?? [])
        {
            if (to is not null) Refuse("to is the last line of a Path3.", statement.Span);
            else if (statement is FieldSyntax f && FirmamentSyntaxFields.SameField(f.Name.Text, "From") && from is null && steps.Count == 0) from = Place(f.Value, home, 0);
            else if (statement is FieldSyntax t && FirmamentSyntaxFields.SameField(t.Name.Text, "To") && from is not null) to = Place(t.Value, home, 0);
            else if (statement is DeclarationSyntax { Type.Name.Text: "Corner" or "Follow" or "Station", Name: { } name, Body: not null } step && from is not null)
            {
                if (name.Text is "from" or "to" || steps.Any(s => s.Name == name.Text) || stations.Any(s => s.Name == name.Text)) Refuse($"'{name.Text}' is taken. Every step has a name of its own.", name.Span);
                else if (step.Type.Name.Text == "Corner") Corner(step); else if (step.Type.Name.Text == "Station") Station(step); else Follow(step);
            }
            else Refuse("a Path3 has from, then any Corner, Follow and Station, each with a name, then to.", statement.Span);
        }
        if (from is null || to is null) Refuse("it needs from and to.", path.Span);
        (why, where) = (reason, at);
        return reason is null ? new(from!, steps, to!) { Stations = stations } : null;

        Dictionary<string, ExpressionSyntax>? Fields(DeclarationSyntax step, params string[] allowed)
        {
            var fields = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
            foreach (var statement in step.Body!.Statements)
                if (statement is not FieldSyntax f || allowed.FirstOrDefault(a => FirmamentSyntaxFields.SameField(f.Name.Text, a)) is not { } key || !fields.TryAdd(key, bind?.Invoke(f.Value) ?? f.Value))
                { Refuse($"{step.Type.Name.Text} '{step.Name!.Text}' takes {string.Join(", ", allowed.Select(a => char.ToLowerInvariant(a[0]) + a[1..]))}, once each.", statement.Span); return null; }
            return fields;
        }

        void Corner(DeclarationSyntax step)
        {
            if (Fields(step, "At", "Radius") is not { } fields) return;
            if (!fields.TryGetValue("At", out var point)) { Refuse($"Corner '{step.Name!.Text}' needs at, the point where its two legs would meet.", step.Span); return; }
            double? radius = null;
            if (fields.TryGetValue("Radius", out var r))
            {
                if (!FirmamentSyntaxValues.TryMeasure(r, "mm", out var mm) || !(mm > 0) || !double.IsFinite(mm)) { Refuse($"the radius of Corner '{step.Name!.Text}' must be a length above zero.", r.Span); return; }
                radius = mm;
            }
            if (Place(point, home, 0) is not { } place) return;
            if (place.IsPort) Refuse($"Corner '{step.Name!.Text}' is at a port, and a path turns before it. Give the corner a point, as {place.Port}.At(0mm, 0mm, 50mm).", point.Span);
            else steps.Add(new(step.Name!.Text, place, null, radius));
        }

        void Station(DeclarationSyntax step)
        {
            if (Fields(step, "After", "Before") is not { } fields) return;
            if (fields.Count != 1) { Refuse($"Station '{step.Name!.Text}' takes after, the length from the step before it, or before, the length to the step after it.", step.Span); return; }
            var (key, value) = fields.Single();
            if (!FirmamentSyntaxValues.TryMeasure(value, "mm", out var mm) || !double.IsFinite(mm) || mm < 0) { Refuse($"Station '{step.Name!.Text}' needs a length of 0mm or more.", value.Span); return; }
            stations.Add(new(step.Name!.Text, steps.Count, mm, key == "Before"));
        }

        void Follow(DeclarationSyntax step)
        {
            if (Fields(step, "Along", "From", "To") is not { } fields) return;
            var name = step.Name!.Text; fields.TryGetValue("Along", out var along); var reference = FirmamentSyntaxValues.Reference(along);
            var (owner, line) = reference?.Split('.') switch { [var here] => (home, Member(home, "Line3", here)), [var there, var member] when layouts(there) is { } other => (other, Member(other, "Line3", member)), _ => (null, null) };
            if (owner is null || line?.Body is null) { Refuse($"Follow '{name}' needs along, a Line3 of a layout{(reference is null ? "" : $", and '{reference}' is not one")}.", (along ?? (SyntaxNodeSpan(step))).Span); return; }
            var ends = new Point3D[2];
            for (var i = 0; i < 2; i++)
            {
                var field = line.Body.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, i == 0 ? "From" : "To"));
                if (field is null || Place(field.Value, owner, 0) is not { Port: null } place || new Path3Source(place, [], place).Evaluate(null, out _) is not { } known)
                { Refuse($"the ends of '{reference}' are not points with three lengths.", along!.Span); return; }
                ends[i] = known.From;
            }
            var whole = (ends[1] - ends[0]).Length; var stretch = new[] { 0d, whole };
            for (var i = 0; i < 2; i++)
                if (fields.TryGetValue(i == 0 ? "From" : "To", out var given) && (!FirmamentSyntaxValues.TryMeasure(given, "mm", out stretch[i]) || !(stretch[i] >= -1e-9 && stretch[i] <= whole + 1e-9)))
                { Refuse(FormattableString.Invariant($"Follow '{name}' takes from and to as lengths along '{reference}', which is {whole:0.###} mm long."), given.Span); return; }
            if (whole < 1e-6) { Refuse($"'{reference}' has no length.", along!.Span); return; }
            Path3Place On(double s) { var p = ends[0] + (ends[1] - ends[0]) * (s / whole); return new(null, new[] { p.X, p.Y, p.Z }.Select(c => FirmamentSyntaxWriter.Expression(Millimetres(c, step.Span))).ToArray()); }
            steps.Add(new(name, On(stretch[0]), On(stretch[1]), null));
        }

        static ExpressionSyntax SyntaxNodeSpan(DeclarationSyntax d) => new ReferenceSyntax(d.Name!, d.Name!.Span);

        Path3Place? Place(ExpressionSyntax value, DeclarationSyntax layout, int depth)
        {
            if (depth > 8) { Refuse("its points name each other in a circle.", value.Span); return null; }
            value = bind?.Invoke(value) ?? value;
            IReadOnlyList<ArgumentSyntax>? three = value switch
            {
                SequenceSyntax { Kind: SequenceKind.List } list => list.Items,
                CallSyntax { Target: ReferenceSyntax { Name.Text: "Point3" } } call => call.Arguments,
                CallSyntax { Target: MemberSyntax { Member.Text: "At" } } call => call.Arguments,
                _ => null,
            };
            if (three is not null)
            {
                if (three.Count != 3 || three.Any(a => a.Name is not null || a.Default is not null)) { Refuse("a point has three lengths.", value.Span); return null; }
                var coordinates = three.Select(a => FirmamentSyntaxWriter.Expression(new Points(Declared, layout, depth).Expression(a.Value))).ToArray();
                if (reason is not null) return null;
                if (value is not CallSyntax { Target: MemberSyntax { Target: var frame } }) return new(null, coordinates);
                if (FirmamentSyntaxValues.Reference(frame) is { } port) return new(port, coordinates);
                Refuse("At is written after a published frame, as Pump.Discharge.At(0mm, 0mm, 50mm).", value.Span); return null;
            }
            if (FirmamentSyntaxValues.Reference(value) is not { } name) { Refuse("a point is Point3(...), a point of the layout, or a port.", value.Span); return null; }
            return Known(name, layout, depth) is { } known ? known : reason is null ? new(name, []) : null;
        }

        Path3Place? Declared(ExpressionSyntax value, DeclarationSyntax layout, int depth) => FirmamentSyntaxValues.Reference(value) is { } name ? Known(name, layout, depth) : null;

        // A point that a layout declares, or null for a name that no layout has.
        Path3Place? Known(string name, DeclarationSyntax layout, int depth)
        {
            var (owner, member) = name.Split('.') switch { [var here] => (layout, here), [var there, var inside] => (layouts(there), inside), _ => (null, "") };
            if (owner is null) return null;
            var point = Member(owner, "Point3", member);
            var written = point?.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Position"))?.Value ?? point?.Initializer
                ?? owner.Body!.Statements.OfType<FieldSyntax>().Where(f => f.Name.Text == member).Select(f => f.Value is TypedValueSyntax typed ? typed.Value : f.Value).FirstOrDefault();
            return written is null ? null : Place(written, owner, depth + 1);
        }
    }

    /// <summary>Puts the lengths of a layout's point in place of its X, Y and Z. A name that no layout has stays, for a port.</summary>
    private sealed class Points(Func<ExpressionSyntax, DeclarationSyntax, int, Path3Place?> find, DeclarationSyntax layout, int depth) : FirmamentSyntaxRewriter
    {
        internal override ExpressionSyntax Expression(ExpressionSyntax e)
        {
            if (e is not MemberSyntax { Member.Text: "X" or "Y" or "Z" } member) return base.Expression(e);
            return find(member.Target, layout, depth) is { Port: null } known ? FirmamentSyntaxParser.ParseExpression("(" + known.Coordinates[member.Member.Text[0] - 'X'] + ")").Expression! : e;
        }
    }
}
