using System.Globalization;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

public enum AssemblyEndCutKind { Square, Miter, Butt, Cope }

/// <summary>How one end of a member is finished. The angle is measured from a square cut, for a cope to the round member's side.</summary>
public sealed record AssemblyMemberEnd(AssemblyEndCutKind Cut, double AngleDegrees, string? Against = null)
{
    /// <summary>The diameter that a cope fits.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? RoundMm { get; init; }
}

/// <summary>A part placed along a line of a layout, which gives it its length.</summary>
/// <param name="RawLengthMm">The length of the line.</param>
/// <param name="FinishedLengthMm">Along the line, between the two finished ends.</param>
/// <param name="StockLengthMm">From the longest point of one end to the longest point of the other: what is taken from the bar.</param>
public sealed record AssemblyMember(string Line, string Section, double RawLengthMm, double FinishedLengthMm, double StockLengthMm,
    AssemblyMemberEnd Start, AssemblyMemberEnd End, double AreaMm2, double VolumeMm3, double WallMm)
{
    /// <summary>The all-round length of each end's outside edge.</summary>
    public double AroundStartMm { get; init; }
    public double AroundEndMm { get; init; }
}

public enum AssemblyWeldKind { Fillet, Butt }

/// <summary>What a Welded contact adds: the cut that fits one part to the other, and the weld that holds them.</summary>
internal sealed record AssemblyWeldSource(AssemblyEndCutKind? Cut, string? Primary, AssemblyWeldKind? Kind, double? SizeMm);

/// <summary>
/// <c>Placement { along: frame.Rail; up: [0,0,1] }</c> stands a part on a line, and a Welded contact between two such parts cuts
/// their ends. Both are settled here, from lines and sections alone, before any part is built: a placement becomes an ordinary
/// one, a length an ordinary argument, and a sloped end an ordinary Extrude that ends on a Plane. A cut never moves anything, and
/// an end is cut once, so there is no order to them and nothing to solve.
/// </summary>
internal sealed class AssemblyMembers
{
    private const double Tolerance = 1e-6;
    private readonly record struct Line(Point3D From, Point3D To)
    {
        internal double Length => (To - From).Length;
        internal Vector3D Direction => (To - From) / Length;
    }

    private sealed class Item
    {
        internal required string Path; internal required DeclarationSyntax Syntax; internal required DeclarationSyntax Placement; internal required DeclarationSyntax Owner;
        internal required string LineName; internal required Line Line; internal required Vector3D X; internal required Vector3D Y;
        internal required string Template; internal required string Length; internal required string Arguments; internal required AssemblyMemberSection Section;
        internal readonly AssemblyMemberEnd[] Ends = [new(AssemblyEndCutKind.Square, 0), new(AssemblyEndCutKind.Square, 0)];
        internal readonly double[] Depths = new double[2]; internal readonly ProfileEndSlope[] Slopes = new ProfileEndSlope[2]; internal readonly string?[] CutBy = new string?[2];
        /// <summary>A coped end's cylinder, in the member's axes from the start of its line.</summary>
        internal readonly ProfileEndRound?[] Rounds = new ProfileEndRound?[2];
        internal double Depth(int end, (double X, double Y) p) => Rounds[end] is { } round ? round.Depth(p, end == 1) : Depths[end] + Slopes[end].At(p);
        internal Vector3D Z => Line.Direction;
        /// <summary>From the end into the member.</summary>
        internal Vector3D Away(int end) => end == 0 ? Z : -Z;
        internal Point3D Node(int end) => end == 0 ? Line.From : Line.To;
    }

    /// <summary>A text and the part declarations in it, with everything else blanked.</summary>
    private sealed record Catalog(string Text, string Declarations, DocumentSyntax Document)
    {
        internal static Catalog Of(string text, DocumentSyntax document)
        {
            var kept = text.ToCharArray();
            foreach (var other in document.Statements.Where(s => s is DirectiveSyntax || s is DeclarationSyntax { Type.Name.Text: "Assembly" or "Subassembly" or "Interface" or "Appearance" or "Material" }))
                for (var i = other.Span.Start; i < other.Span.Start + other.Span.Length; i++) if (kept[i] is not ('\r' or '\n')) kept[i] = ' ';
            return new(text, new string(kept), document);
        }

        internal DeclarationSyntax? Find(string name) => Document.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d is { Type.Name.Text: "Struct", Body: not null } && d.Name?.Text == name && d.Modifiers.Any(m => m.Name.Text == "Template"));
    }

    private readonly Dictionary<(string Owner, string Path), AssemblyMember> found = []; private readonly Dictionary<string, string?> roots = new(StringComparer.Ordinal);

    private readonly Dictionary<(string Owner, string Path), AssemblyPathSource> paths = [];

    private readonly Dictionary<(string Owner, string Path), AssemblyStationSource> stations = [];

    internal bool Any => found.Count > 0;

    /// <summary>The same tree with each member's record on its occurrence.</summary>
    internal AssemblyMemberSource Attach(string owner, AssemblyMemberSource root)
    {
        if (found.Count == 0 && paths.Count == 0 && stations.Count == 0) return root;
        AssemblyMemberSource Visit(AssemblyMemberSource item, string? path) => item.IsEncapsulatedDefinition && path is not null ? item with { AtStation = stations.TryGetValue((owner, path), out var place) ? place : item.AtStation } : item with
        {
            Member = path is not null && found.TryGetValue((owner, path), out var member) ? member : item.Member,
            AlongPath = path is not null && paths.TryGetValue((owner, path), out var along) ? along : item.AlongPath,
            AtStation = path is not null && stations.TryGetValue((owner, path), out var at) ? at : item.AtStation,
            Children = item.Children.Select(c => Visit(c, path is null ? c.Name : path + "." + c.Name)).ToArray(),
        };
        return Visit(root, null);
    }

    internal string? Root(string owner) => roots.GetValueOrDefault(owner);

    private static bool IsAlong(FieldSyntax f) => FirmamentSyntaxFields.SameField(f.Name.Text, "Along");

    /// <summary>An assembly in the tree that stands along a path.</summary>
    internal static bool IsRun(DeclarationSyntax d) => d is { Occurrence: true, Type.Name.Text: "Assembly", Body: not null }
        && d.Body.Statements.OfType<DeclarationSyntax>().Any(p => p is { Type.Name.Text: "Placement", Body: not null } && p.Body.Statements.OfType<FieldSyntax>().Any(f => IsAlong(f) && !IsStation(f.Value)));

    /// <summary>lines.Supply.Drain is a place on a path, and so are lines.Supply.from and lines.Supply.to.</summary>
    private static bool IsStation(ExpressionSyntax value) => FirmamentSyntaxValues.Reference(value)?.Split('.').Length == 3;

    internal bool IsRun(string owner, string occurrence) => paths.TryGetValue((owner, Root(owner) is { } root && occurrence.StartsWith(root + ".", StringComparison.Ordinal) ? occurrence[(root.Length + 1)..] : occurrence), out var path) && path.IsRun;

    /// <summary>The occurrence and the end that a contact's side names, or null for a side that names a Region.</summary>
    internal (string Occurrence, string End)? End(string owner, string path)
    {
        var dot = path.LastIndexOf('.'); var end = dot < 0 ? "" : path[(dot + 1)..];
        var (part, which) = end is "Start" or "End" ? (path[..dot], end) : (path, "");
        return found.ContainsKey((owner, part)) || paths.ContainsKey((owner, part)) ? (roots[owner] + "." + part, which) : null;
    }

    /// <param name="parts">The part declarations of the unit's module, when its own text no longer holds them.</param>
    /// <param name="add">Takes the Struct of each finished shape, for parts that are built from their module.</param>
    internal static AssemblyMembers Lower(ref string source, Func<string>? parts, Action<string, string>? add, Func<FirmamentV2SourceSpan, SemanticSourceSpan?> map, List<AssemblyDiagnostic> diagnostics)
    {
        var result = new AssemblyMembers();
        if (!source.Contains("long", StringComparison.Ordinal)) return result;
        var text = source; var document = FirmamentSyntaxParser.Parse(source).Document;
        var owners = document.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Assembly" or "Subassembly", Body: not null, Name: not null }).ToArray();
        // Text made by a pattern has no place of its own, so the nearest thing round it that was written is shown.
        SemanticSourceSpan? Written(FirmamentV2SourceSpan span) => map(span)
            ?? FirmamentSyntaxTraversal.Declarations(document).Where(d => d.Span.Start <= span.Start && d.Span.Start + d.Span.Length >= span.Start + span.Length).OrderBy(d => d.Span.Length).Select(d => map(d.Span)).FirstOrDefault(s => s is not null);
        void Error(string code, string message, FirmamentV2SourceSpan span) => diagnostics.Add(new("assembly-member-" + code, message) { SourceSpan = Written(span) });

        var own = Catalog.Of(source, document); var module = new Lazy<Catalog?>(() => parts?.Invoke() is { } written ? Catalog.Of(written, FirmamentSyntaxParser.Parse(written).Document) : null);
        (Catalog In, DeclarationSyntax Struct)? Template(string name) => own.Find(name) is { } here ? (own, here) : module.Value?.Find(name) is { } there ? (module.Value, there) : null;
        var sections = new Dictionary<string, AssemblyMemberSection?>(StringComparer.Ordinal);
        var sweeps = new Dictionary<string, Path3Sweep?>(StringComparer.Ordinal);
        var edits = new List<(FirmamentV2SourceSpan Span, string Text)>(); var added = new Dictionary<string, (string Name, string Text)>(StringComparer.Ordinal);

        foreach (var owner in owners)
        {
            var items = new Dictionary<string, Item>(StringComparer.Ordinal); var refused = new HashSet<string>(StringComparer.Ordinal);
            var root = owner.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Occurrence);
            result.roots[owner.Name!.Text] = root?.Name?.Text;
            foreach (var (path, part) in Parts(owner.Body!.Statements, null))
                if (part.Body?.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Placement") is { Body: not null } placement
                    && placement.Body.Statements.OfType<FieldSyntax>().Any(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Along")))
                    if (placement.Body.Statements.OfType<FieldSyntax>().First(IsAlong) is var on && IsStation(on.Value)) ReadStation(owner, path, placement, on);
                    else if (Read(owner, path, part, placement) is { } item) items.Add(path, item); else refused.Add(path);
            foreach (var (path, group) in Groups(owner.Body!.Statements, null))
                if (group.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d is { Type.Name.Text: "Placement", Body: not null }) is { } placement
                    && placement.Body!.Statements.OfType<FieldSyntax>().FirstOrDefault(IsAlong) is { } on && IsStation(on.Value)) ReadStation(owner, path, placement, on);
            foreach (var (path, run) in Runs(owner.Body!.Statements, null))
            {
                var placement = run.Body!.Statements.OfType<DeclarationSyntax>().First(d => d.Type.Name.Text == "Placement"); var along = placement.Body!.Statements.OfType<FieldSyntax>().First(IsAlong);
                if (placement.Body.Statements.FirstOrDefault(s => s != along) is { } other) Error("field-unknown", $"'{path}' stands along a path, so its Placement takes along alone.", other.Span);
                else if (run.Body.Statements.FirstOrDefault(s => s != placement && s is not FieldSyntax) is { } more) Error("run-content", $"'{path}' is a pipe run, whose parts come from its path. It holds nothing else.", more.Span);
                else ReadPath(owner, path, run, placement, along, null);
            }
            foreach (var contact in FirmamentSyntaxTraversal.Declarations(document).Where(d => Inside(owner, d) && AssemblyWeld.IsContact(d)))
                Cut(contact, items, refused, root?.Name?.Text);
            foreach (var item in items.Values) Write(owner.Name!.Text, item);
        }
        if (edits.Count == 0) return result;
        foreach (var (span, replacement) in edits.OrderByDescending(e => e.Span.Start)) text = text.Remove(span.Start, span.Length).Insert(span.Start, replacement);
        source = text + string.Concat(added.Values.Select(a => "\n" + a.Text));
        return result;

        Item? Read(DeclarationSyntax owner, string path, DeclarationSyntax part, DeclarationSyntax placement)
        {
            FieldSyntax? along = null, up = null;
            foreach (var statement in placement.Body!.Statements)
            {
                if (statement is FieldSyntax f && FirmamentSyntaxFields.SameField(f.Name.Text, "Along") && along is null) along = f;
                else if (statement is FieldSyntax g && FirmamentSyntaxFields.SameField(g.Name.Text, "Up") && up is null) up = g;
                else { Error("field-unknown", $"'{path}' stands along a line, so its Placement takes along and up, once each. The line gives the place and the length.", statement.Span); return null; }
            }
            // A path gives the part its whole shape, and a line is a path without corners to a part that takes one.
            var bent = LayoutPath3.Find(document, FirmamentSyntaxValues.Reference(along!.Value) ?? "") is not null
                || part.Initializer is SpecializationSyntax { Target: ReferenceSyntax swept } && Template(swept.Name.Text)?.Struct.Modifiers.Single(m => m.Name.Text == "Template").Arguments.Any(a => FirmamentSyntaxValues.Reference(a.Value) == "Path3") == true;
            if (bent) { ReadPath(owner, path, part, placement, along, up); return null; }
            if (LineAt(along!.Value, owner, out var why) is not { } line) { Error("line-unresolved", $"'{path}': {why}", along.Value.Span); return null; }
            if (line.Length <= Tolerance) { Error("line-empty", $"'{path}' stands along a line whose two ends are the same point.", along.Value.Span); return null; }
            Vector3D hint;
            if (up is null) hint = new[] { new Vector3D(0, 0, 1), new Vector3D(0, 1, 0), new Vector3D(1, 0, 0) }.OrderBy(v => Math.Abs(v.Dot(line.Direction))).First();
            else if (FirmamentSyntaxValues.Vector(up.Value, "", out var u) && u.Length == 3 && u.All(double.IsFinite)) hint = new(u[0], u[1], u[2]);
            else { Error("up-invalid", $"'{path}' needs up as a direction, such as [0, 0, 1].", up.Span); return null; }
            var z = line.Direction; var y = hint - z * hint.Dot(z);
            if (y.Length < 1e-9 * Math.Max(hint.Length, 1)) { Error("up-parallel", $"'{path}' runs along its own up direction, so up does not say how it is turned. Give another.", (up ?? along).Value.Span); return null; }
            y /= y.Length;

            if (part.Initializer is not SpecializationSyntax { Target: ReferenceSyntax template } application)
            { Error("template-required", $"'{path}' must be a Template whose length is left out, as SquareTube<width: 40mm, wall: 3mm>. The line gives the length.", part.Span); return null; }
            if (Template(template.Name.Text) is not var (home, declared)) { Error("template-unknown", $"'{path}' uses '{template.Name.Text}', which is not a Template Struct of this document or its includes.", template.Span); return null; }
            var given = application.Arguments; var parameters = declared.Modifiers.Single(m => m.Name.Text == "Template").Arguments;
            var open = parameters.Where((p, i) => p.Default is null && FirmamentSyntaxValues.Reference(p.Value) == "Length" && p.Name is not null
                && !given.Any(a => a.Name?.Text == p.Name.Text) && !(i < given.Count && given[i].Name is null)).Select(p => p.Name!.Text).ToArray();
            if (open.Length != 1)
            {
                Error("length-parameter", open.Length == 0
                    ? $"'{path}' is given every length of '{template.Name.Text}'. The line gives one of them, so leave the member's own length out."
                    : $"'{path}' leaves out {string.Join(", ", open)}. Leave out only the member's own length, which the line gives.", application.Span);
                return null;
            }
            // Positional arguments can only come first, so the length always has its name.
            var arguments = string.Join(", ", given.Select(a => text.Substring(a.Span.Start, a.Span.Length)));
            var partial = $"{template.Name.Text}<{arguments}>";
            if (!sections.TryGetValue(partial, out var section))
            {
                section = sections[partial] = AssemblyMemberSection.Read(home.Declarations, template.Name.Text, Application(template.Name.Text, arguments, open[0], 1000), 1000, out var refusal);
                if (section is null) Error("section-invalid", $"'{path}' stands along a line, and '{partial}' {refusal}.", application.Span);
            }
            if (section is null) return null;
            if (up is null && !section.TurnsAlike)
            { Error("up-required", $"'{path}' has a section that looks different when it is turned, so its Placement must say which way is up, as up: [0, 0, 1].", placement.Span); return null; }
            return new()
            {
                Path = path, Syntax = part, Placement = placement, Owner = owner, LineName = FirmamentSyntaxWriter.Expression(along.Value), Line = line, X = y.Cross(z), Y = y,
                Template = template.Name.Text, Length = open[0], Arguments = arguments, Section = section, Depths = { [1] = line.Length },
            };
        }

        // A part or an assembly that stands at one place of a path. Its In and Out say how it lies there.
        void ReadStation(DeclarationSyntax owner, string path, DeclarationSyntax placement, FieldSyntax along)
        {
            FieldSyntax? up = null, reverse = null;
            foreach (var statement in placement.Body!.Statements.Where(s => s != along))
                if (statement is FieldSyntax f && FirmamentSyntaxFields.SameField(f.Name.Text, "Up") && up is null) up = f;
                else if (statement is FieldSyntax g && FirmamentSyntaxFields.SameField(g.Name.Text, "Reverse") && reverse is null) reverse = g;
                else { Error("field-unknown", $"'{path}' stands at a place on a path, so its Placement takes along, up and reverse, once each.", statement.Span); return; }
            Vector3D? hint = null;
            if (up is not null)
            {
                if (!FirmamentSyntaxValues.Vector(up.Value, "", out var u) || u.Length != 3 || !u.All(double.IsFinite) || u.All(c => c == 0)) { Error("up-invalid", $"'{path}' needs up as a direction, such as [0, 0, 1].", up.Span); return; }
                hint = new(u[0], u[1], u[2]);
            }
            var turned = (reverse?.Value as LiteralSyntax)?.Raw; if (reverse is not null && turned is not ("true" or "false")) { Error("reverse-invalid", $"'{path}': reverse is true or false.", reverse.Span); return; }
            var reference = FirmamentSyntaxValues.Reference(along.Value)!; var cut = reference.LastIndexOf('.'); var line = reference[..cut]; var station = reference[(cut + 1)..];
            if (Layout(line.Split('.')[0], owner) is not { } layout || layout.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Path3" && d.Name?.Text == line.Split('.')[1]) is not { } drawn)
            { Error("line-unresolved", $"'{path}': there is no Path3 '{line}' in a layout.", along.Value.Span); return; }
            if (LayoutPath3.Read(drawn, layout, name => Layout(name, owner), null, out var why, out var where) is not { } route) { Error("path-invalid", $"Path3 '{line}': {why}", where); return; }
            if (station is not ("from" or "to") && route.Stations.All(s => s.Name != station))
            { Error("station-unknown", $"'{path}': Path3 '{line}' has no Station '{station}'. It has {string.Join(", ", route.Stations.Select(s => s.Name).Concat(["from", "to"]))}.", along.Value.Span); return; }
            result.stations[(owner.Name!.Text, path)] = new(line, station, route, hint, turned == "true", Written(along.Span));
            edits.Add((placement.Span, "Placement LegacyExplicit = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];"));
        }

        void ReadPath(DeclarationSyntax owner, string path, DeclarationSyntax part, DeclarationSyntax placement, FieldSyntax along, FieldSyntax? up)
        {
            var reference = FirmamentSyntaxWriter.Expression(along.Value);
            if (up is not null) { Error("up-invalid", $"'{path}' is round and stands along a path, so it has no up. Leave it out.", up.Span); return; }
            Path3Source? route;
            if (reference.Split('.') is [var layoutName, var member] && Layout(layoutName, owner) is { } layout && layout.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Path3" && d.Name?.Text == member) is { } drawn)
            {
                route = LayoutPath3.Read(drawn, layout, name => Layout(name, owner), null, out var why, out var where);
                if (route is null) { Error("path-invalid", $"Path3 '{reference}': {why}", where); return; }
            }
            else
            {
                if (LineAt(along.Value, owner, out var why) is not { } line) { Error("line-unresolved", $"'{path}': {why!.Replace("a Line3 of a layout, as along: frame.Rail", "a Path3 or a Line3 of a layout, as along: lines.Supply", StringComparison.Ordinal)}", along.Value.Span); return; }
                Path3Place P(Point3D p) => new(null, new[] { p.X, p.Y, p.Z }.Select(c => $"({N(c)}mm)").ToArray());
                route = new(P(line.From), [], P(line.To));
            }
            if (part.Initializer is not SpecializationSyntax { Target: ReferenceSyntax template } application)
            { Error("template-required", $"'{path}' must be a Template whose Path3 is left out, as RoundWire<diameter: 2mm, bend: 10mm>. The path gives it.", part.Span); return; }
            if (Template(template.Name.Text) is not var (home, declared)) { Error("template-unknown", $"'{path}' uses '{template.Name.Text}', which is not a Template Struct of this document or its includes.", template.Span); return; }
            var given = application.Arguments;
            var open = declared.Modifiers.Single(m => m.Name.Text == "Template").Arguments.Where((p, i) => p.Name is not null && FirmamentSyntaxValues.Reference(p.Value) == "Path3"
                && !given.Any(a => a.Name?.Text == p.Name.Text) && !(i < given.Count && given[i].Name is null)).Select(p => p.Name!.Text).ToArray();
            if (open.Length != 1)
            {
                Error("path-parameter", $"'{path}' stands along a Path3, and '{template.Name.Text}' leaves {(open.Length == 0 ? "no Path3 parameter to give" : "out more than one Path3")}. Use a Struct that sweeps along one, such as BentTube or RoundWire.", application.Span);
                return;
            }
            var arguments = string.Join(", ", given.Select(a => text.Substring(a.Span.Start, a.Span.Length))); var partial = $"{template.Name.Text}<{arguments}>";
            var probe = new Path3Geometry(Point3D.Origin, [], new(0, 0, 1000));
            if (!sweeps.TryGetValue(partial, out var sweep))
            {
                sweep = sweeps[partial] = AssemblyPaths.Sweep(home.Declarations, template.Name.Text, $"{template.Name.Text}<{arguments}{(arguments.Length == 0 ? "" : ", ")}{open[0]}: {probe.Write()}>", probe, out var refusal);
                if (sweep is null) Error("section-invalid", $"'{path}' stands along a path, and '{partial}' {refusal}.", application.Span);
            }
            if (sweep is null) return;
            var isRun = part.Type.Name.Text == "Assembly";
            result.paths[(owner.Name!.Text, path)] = new(reference, partial, open[0], route, sweep, Written(along.Span)) { IsRun = isRun };
            if (isRun)
            {
                if (sweep.WallMm <= 0) { Error("run-solid", $"'{path}' is a pipe run, and '{partial}' is solid. Use a hollow one, such as PipeRun.", application.Span); return; }
                if (new[] { "Pipe", "Elbow" }.FirstOrDefault(n => Template(n) is null) is { } missing) { Error("run-parts", $"'{path}' is made of Pipe and Elbow, and there is no '{missing}'. Write Use Standard.Piping; or a Struct of that name.", part.Span); return; }
                // One of each stands for all the pieces until the path is known, so that they are found the way any part is.
                var fields = string.Concat(part.Body!.Statements.OfType<FieldSyntax>().Select(f => " " + text.Substring(f.Span.Start, f.Span.Length) + ";"));
                const string here = "Placement LegacyExplicit = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];"; var size = $"diameter: {N(sweep.DiameterMm)}mm, wall: {N(sweep.WallMm)}mm";
                edits.Add((part.Span, FirmamentSourceSpelling.Normalize($"<Assembly {part.Name!.Text}> {here} <Part Pipe = Pipe<{size}, length: 1mm>>{fields} {here} </Part> <Part Elbow = Elbow<{size}, bend: {N(sweep.BendMm ?? sweep.DiameterMm)}mm, angle: 90deg>>{fields} {here} </Part> </Assembly>")));
                return;
            }
            // Where it lies is known when its path is. Until then it has no frame that anything else could hold on to.
            edits.Add((placement.Span, "Placement LegacyExplicit = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];"));
        }

        void Cut(DeclarationSyntax contact, Dictionary<string, Item> items, HashSet<string> refused, string? root)
        {
            var weld = AssemblyWeld.Read(contact, root, (_, _, _) => { });
            if (weld is null) return; // reported when contacts are read
            var name = contact.Name?.Text;
            var a = Side(weld.A); var b = Side(weld.B);
            if (weld.Source.Cut is null or AssemblyEndCutKind.Square) return;
            (Item Item, int End)? Side(string path)
            {
                var end = path.EndsWith(".Start", StringComparison.Ordinal) ? 0 : path.EndsWith(".End", StringComparison.Ordinal) ? 1 : -1;
                return items.TryGetValue(end < 0 ? path : path[..path.LastIndexOf('.')], out var item) ? (item, end) : null;
            }
            // A member with a mistake of its own has said so.
            if (new[] { weld.A, weld.B }.Any(p => refused.Contains(p) || p.Contains('.') && refused.Contains(p[..p.LastIndexOf('.')]))) return;
            if (a is not { } first || b is not { } second)
            { Error("cut-needs-members", $"'{name}' cuts the ends of members, and '{(a is null ? weld.A : weld.B)}' is not a part of this assembly placed along a line, as Rail or Rail.End.", contact.Span); return; }
            if (ReferenceEquals(first.Item, second.Item)) { Error("cut-same-member", $"'{name}' names '{first.Item.Path}' twice.", contact.Span); return; }
            if (weld.Source.Cut == AssemblyEndCutKind.Miter)
            {
                if (first.End < 0 || second.End < 0) { Error("cut-end-required", $"'{name}' is a miter, so it names two ends, as Rail.End and Side.Start.", contact.Span); return; }
                if ((first.Item.Node(first.End) - second.Item.Node(second.End)).Length > Tolerance)
                {
                    Error("cut-apart", FormattableString.Invariant($"'{name}' is a miter, and '{weld.A}' and '{weld.B}' end {(first.Item.Node(first.End) - second.Item.Node(second.End)).Length:0.###} mm apart. A miter needs lines that share an end."), contact.Span);
                    return;
                }
                Vector3D away = first.Item.Away(first.End), other = second.Item.Away(second.End), normal = away - other;
                if (away.Cross(other).Length < 1e-6) { Error("cut-collinear", $"'{name}' is a miter of two members in one line. Leave the cut out; their square ends already meet.", contact.Span); return; }
                // Of the planes that halve the corner, this one has each member wholly on its own side.
                if (Take(first, name!, contact) && Take(second, name!, contact))
                {
                    End(first.Item, first.End, first.Item.Node(first.End), normal, AssemblyEndCutKind.Miter, second.Item.Path);
                    End(second.Item, second.End, second.Item.Node(second.End), normal, AssemblyEndCutKind.Miter, first.Item.Path);
                }
                return;
            }
            var cope = weld.Source.Cut == AssemblyEndCutKind.Cope;
            var through = weld.Source.Primary is { } primary ? primary == first.Item.Path ? first : primary == second.Item.Path ? second : ((Item Item, int End)?)null
                : first.End < 0 && second.End >= 0 ? first : second.End < 0 && first.End >= 0 ? second : null;
            if (through is not { } runs)
            {
                Error("cut-primary", weld.Source.Primary is null ? $"'{name}' is a {(cope ? "cope" : "butt")}, so it must say which member runs through, as primary: {first.Item.Path}."
                    : $"'{name}': primary is '{weld.Source.Primary}', which is neither '{first.Item.Path}' nor '{second.Item.Path}'.", contact.Span);
                return;
            }
            var stops = ReferenceEquals(runs.Item, first.Item) ? second : first;
            if (stops.End < 0) { Error("cut-end-required", $"'{name}' trims '{stops.Item.Path}', so it must say which end, as {stops.Item.Path}.End.", contact.Span); return; }
            if (!Take(stops, name!, contact)) return;
            if (cope) { Cope(stops.Item, stops.End, runs.Item, name!, contact); return; }
            // Come in along the trimmed member and stop at the first side of the one that runs through.
            var p = runs.Item; var inward = -stops.Item.Away(stops.End); var far = stops.Item.Node(stops.End) - inward * (stops.Item.Line.Length + 1e4);
            (double X, double Y) heading = (inward.Dot(p.X), inward.Dot(p.Y)); var across = Math.Sqrt(heading.X * heading.X + heading.Y * heading.Y);
            if (across < 1e-6) { Error("cut-collinear", $"'{name}' butts '{stops.Item.Path}' against '{p.Path}', which runs the same way.", contact.Span); return; }
            var start = far - p.Line.From;
            if (p.Section.FirstMet((start.Dot(p.X), start.Dot(p.Y)), (heading.X / across, heading.Y / across)) is not { } met)
            { Error("cut-misses", $"'{name}': the line of '{stops.Item.Path}' passes '{p.Path}' without meeting it.", contact.Span); return; }
            if (met.Normal is not { } side)
            {
                Error("cut-curved", $"'{name}' would end '{stops.Item.Path}' flat against the round side of '{p.Path}', which leaves a gap that a weld cannot be drawn across. "
                    + "Use cut: Cope, which shapes the end to fit.", contact.Span);
                return;
            }
            End(stops.Item, stops.End, p.Line.From + p.X * met.At.X + p.Y * met.At.Y, p.X * side.X + p.Y * side.Y, AssemblyEndCutKind.Butt, p.Path);
        }

        void Cope(Item item, int end, Item runs, string name, DeclarationSyntax contact)
        {
            if (runs.Section.Round is not { } round)
            { Error("cope-flat", $"'{name}' copes '{item.Path}' to '{runs.Path}', whose outside is not round. Use cut: Butt against a flat side.", contact.Span); return; }
            var at = runs.Line.From + runs.X * round.Center.X + runs.Y * round.Center.Y - item.Line.From;
            var against = new ProfileEndRound(new(at.Dot(item.X), at.Dot(item.Y), at.Dot(item.Z)), Direction3D.Create(new(runs.Z.Dot(item.X), runs.Z.Dot(item.Y), runs.Z.Dot(item.Z))), round.Radius).Nearest();
            if (!against.Meets) { Error("cut-collinear", $"'{name}' copes '{item.Path}' to '{runs.Path}', which runs the same way.", contact.Span); return; }
            var reach = item.Section.Outer.Curves.SelectMany(c => ProfileExtrusionEnds.Along(c, 64)).Select(against.Lateral).ToArray(); var middle = against.Depth((0, 0), end == 1);
            if (reach.Max() < -round.Radius || reach.Min() > round.Radius) { Error("cut-misses", $"'{name}': the line of '{item.Path}' passes '{runs.Path}' without meeting it.", contact.Span); return; }
            if (double.IsNaN(middle) || reach.Any(d => Math.Abs(d) > round.Radius * (1 + 1e-9)))
            {
                Error("cope-wide", FormattableString.Invariant($"'{name}': '{item.Path}' reaches {Math.Max(reach.Max(), -reach.Min()):0.###} mm to the side of the centre of '{runs.Path}', whose radius is {round.Radius:0.###} mm. ")
                    + "A coped end must lie within the round member. Let the wider one run through, or bring their lines together.", contact.Span);
                return;
            }
            item.Rounds[end] = against; item.Depths[end] = middle;
            item.Ends[end] = new(AssemblyEndCutKind.Cope, Math.Round(Math.Asin(Math.Min(1, Math.Abs(item.Z.Dot(runs.Z)))) * 180 / Math.PI, 6), runs.Path) { RoundMm = Math.Round(2 * round.Radius, 9) };
        }

        bool Take((Item Item, int End) side, string name, DeclarationSyntax contact)
        {
            if (side.Item.CutBy[side.End] is { } earlier)
            {
                Error("cut-twice", $"'{name}' and '{earlier}' both cut the {(side.End == 0 ? "Start" : "End")} of '{side.Item.Path}'. An end is cut once: leave the cut out of one of them.", contact.Span);
                return false;
            }
            side.Item.CutBy[side.End] = name; return true;
        }

        static void End(Item item, int end, Point3D at, Vector3D normal, AssemblyEndCutKind kind, string against)
        {
            double x = normal.Dot(item.X), y = normal.Dot(item.Y), z = normal.Dot(item.Z);
            double Slope(double across) => Math.Abs(across / z) < 1e-9 ? 0d : -across / z;
            var slope = new ProfileEndSlope(Slope(x), Slope(y)); var from = at - item.Line.From;
            item.Slopes[end] = slope; item.Depths[end] = from.Dot(item.Z) - slope.At((from.Dot(item.X), from.Dot(item.Y)));
            item.Ends[end] = new(kind, Math.Round(Math.Atan(slope.Steepness) * 180 / Math.PI, 6), against);
        }

        void Write(string owner, Item item)
        {
            var length = item.Depths[1] - item.Depths[0]; var section = item.Section;
            // The walls run from one plane to the other, so the shortest one says whether the ends cross.
            var apart = new ProfileEndSlope(item.Slopes[0].X - item.Slopes[1].X, item.Slopes[0].Y - item.Slopes[1].Y);
            var coped = item.Rounds[0] is not null || item.Rounds[1] is not null;
            var outside = coped ? section.Outer.Curves.SelectMany(c => ProfileExtrusionEnds.Along(c, 720)).ToArray() : [];
            if (coped ? outside.Min(p => item.Depth(1, p) - item.Depth(0, p)) <= Tolerance : length - section.Reach(apart) <= Tolerance)
            { Error("cuts-cross", FormattableString.Invariant($"The cuts at the two ends of '{item.Path}' meet: its line is {item.Line.Length:0.###} mm long, which is too short for them."), item.Syntax.Span); return; }
            var origin = item.Line.From + item.Z * item.Depths[0];
            var sloped = coped || item.Slopes[0] != default || item.Slopes[1] != default;
            var rounded = Math.Round(length, 9);
            var definition = sloped ? Finished(item) : item.Template;
            edits.Add((item.Syntax.Initializer!.Span, Application(definition, item.Arguments, item.Length, rounded)));
            edits.Add((item.Placement.Span, $"Placement {{ From: Origin; To: World; TranslateLocal: [{N(origin.X)}mm, {N(origin.Y)}mm, {N(origin.Z)}mm]; Normal: [{N(item.Z.X)}, {N(item.Z.Y)}, {N(item.Z.Z)}]; Up: [{N(item.Y.X)}, {N(item.Y.Y)}, {N(item.Y.Z)}]; }}"));
            result.found[(owner, item.Path)] = new(item.LineName, item.Arguments.Length == 0 ? item.Template : $"{item.Template}<{item.Arguments}>", item.Line.Length, rounded,
                coped ? Math.Round(outside.Max(p => item.Depth(1, p)) - outside.Min(p => item.Depth(0, p)), 4) : rounded + section.Reach(item.Slopes[1]) + section.Reach(new(-item.Slopes[0].X, -item.Slopes[0].Y)), item.Ends[0], item.Ends[1], section.AreaMm2,
                section.AreaMm2 * (rounded + item.Slopes[1].At(section.Centroid) - item.Slopes[0].At(section.Centroid)), section.WallMm)
                { AroundStartMm = Around(0), AroundEndMm = Around(1) };
            double Around(int end) => item.Rounds[end] is null ? section.Around(item.Slopes[end]) : Math.Round(section.Outer.Curves.Sum(c =>
            {
                var points = ProfileExtrusionEnds.Along(c, 4000).Select(p => new Point3D(p.X, p.Y, item.Depth(end, p))).ToArray();
                return points.Zip(points.Skip(1)).Sum(p => (p.Second - p.First).Length);
            }), 4);
        }

        // The same Struct with its Extrude ending on the cuts. Members cut alike share it, at whatever length.
        string Finished(Item item)
        {
            var key = string.Join("|", item.Template, K(item.Slopes[0].X), K(item.Slopes[0].Y), K(item.Slopes[1].X), K(item.Slopes[1].Y));
            // A cylinder is placed from its own end, so members of any length share it.
            (Point3D At, Vector3D Along, double Radius)? Runner(int end) => item.Rounds[end] is { } round ? (round.Center - new Vector3D(0, 0, item.Depths[end]), round.Axis.ToVector(), round.Radius) : null;
            for (var end = 0; end < 2; end++) if (Runner(end) is var (at, along, radius)) key += $"|{end}:{K(at.X)},{K(at.Y)},{K(at.Z)},{K(along.X)},{K(along.Y)},{K(along.Z)},{K(radius)}";
            if (added.TryGetValue(key, out var known)) return known.Name;
            // Units of one module share its parts, so there a shape is named by what it is.
            var name = $"{item.Template}_Cut" + (add is null ? (added.Count(a => a.Key.StartsWith(item.Template + "|", StringComparison.Ordinal)) + 1).ToString(CultureInfo.InvariantCulture)
                : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..8]);
            var (home, declared) = Template(item.Template)!.Value;
            var extrude = declared.Body!.Statements.OfType<DeclarationSyntax>().First(d => d.Type.Name.Text == "Extrude");
            var changes = new List<(FirmamentV2SourceSpan Span, string Text)> { (declared.Name!.Span, name) };
            var planes = "";
            for (var end = 0; end < 2; end++)
            {
                var runner = Runner(end);
                if (item.Slopes[end] == default && runner is null) continue;
                changes.Add((extrude.Body!.Statements.OfType<FieldSyntax>().Single(f => FirmamentSyntaxFields.SameField(f.Name.Text, end == 0 ? "From" : "To")).Value.Span, end == 0 ? "EndCuts.Start" : "EndCuts.End"));
                if (runner is var (at, along, radius))
                {
                    var name1 = end == 0 ? "Start" : "End"; var z = end == 0 ? $"{K(at.Z)}mm" : $"{item.Length} {(at.Z < 0 ? "-" : "+")} {K(Math.Abs(at.Z))}mm";
                    planes += $"        Axis {name1}Axis {{ origin: [{K(at.X)}mm, {K(at.Y)}mm, {z}]; direction: [{K(along.X)}, {K(along.Y)}, {K(along.Z)}] }}\n        Cylinder {name1} {{ axis: {name1}Axis; radius: {K(radius)}mm }}\n";
                    continue;
                }
                planes += $"        Plane {(end == 0 ? "Start" : "End")} {{ Origin: [0mm, 0mm, {(end == 0 ? "0mm" : item.Length)}]; Normal: [{K(-item.Slopes[end].X)}, {K(-item.Slopes[end].Y)}, 1] }}\n";
            }
            changes.Add((new(extrude.Span.Start, 0), $"Concept Struct EndCuts {{\n{planes}    }}\n    "));
            var copy = home.Text.Substring(declared.Span.Start, declared.Span.Length);
            foreach (var (span, replacement) in changes.OrderByDescending(c => c.Span.Start)) copy = copy.Remove(span.Start - declared.Span.Start, span.Length).Insert(span.Start - declared.Span.Start, replacement);
            added[key] = (name, copy); add?.Invoke(name, copy);
            return name;
        }

        // A slope that differs only by rounding is the same cut.
        static string K(double value) => (Math.Round(value, 12) + 0.0).ToString("0.############", CultureInfo.InvariantCulture);
        static string N(double value) => (Math.Round(value, 12) + 0.0).ToString("0.############", CultureInfo.InvariantCulture);

        static string Application(string template, string arguments, string parameter, double length) =>
            $"{template}<{arguments}{(arguments.Length == 0 ? "" : ", ")}{parameter}: {N(length)}mm>";

        static bool Inside(DeclarationSyntax owner, DeclarationSyntax d) => d.Span.Start > owner.Span.Start && d.Span.Start + d.Span.Length <= owner.Span.Start + owner.Span.Length;

        static IEnumerable<(string Path, DeclarationSyntax Part)> Parts(IEnumerable<StatementSyntax> statements, string? group)
        {
            foreach (var d in statements.OfType<DeclarationSyntax>().Where(d => d.Occurrence && d.Name is not null))
            {
                // The outermost tag is the assembly itself, and is not part of a path written inside it.
                if (d.Type.Name.Text == "Part") yield return (string.IsNullOrEmpty(group) ? d.Name!.Text : group + "." + d.Name!.Text, d);
                else if (d.Body is not null) foreach (var inner in Parts(d.Body.Statements, group is null ? "" : group.Length == 0 ? d.Name!.Text : group + "." + d.Name!.Text)) yield return inner;
            }
        }

        // Every assembly in the tree below the outermost one.
        static IEnumerable<(string Path, DeclarationSyntax Group)> Groups(IEnumerable<StatementSyntax> statements, string? group)
        {
            foreach (var d in statements.OfType<DeclarationSyntax>().Where(d => d is { Occurrence: true, Name: not null, Body: not null } && d.Type.Name.Text == "Assembly"))
            {
                var path = string.IsNullOrEmpty(group) ? d.Name!.Text : group + "." + d.Name!.Text;
                if (group is not null) yield return (path, d);
                foreach (var inner in Groups(d.Body!.Statements, group is null ? "" : path)) yield return inner;
            }
        }

        // An assembly in the tree that stands along a path is made of pipes and elbows.
        static IEnumerable<(string Path, DeclarationSyntax Run)> Runs(IEnumerable<StatementSyntax> statements, string? group)
        {
            foreach (var d in statements.OfType<DeclarationSyntax>().Where(d => d is { Occurrence: true, Name: not null, Body: not null } && d.Type.Name.Text == "Assembly"))
            {
                var path = string.IsNullOrEmpty(group) ? d.Name!.Text : group + "." + d.Name!.Text;
                if (group is not null && IsRun(d)) yield return (path, d);
                else foreach (var inner in Runs(d.Body!.Statements, group is null ? "" : path)) yield return inner;
            }
        }

        Line? LineAt(ExpressionSyntax value, DeclarationSyntax owner, out string? why)
        {
            why = null;
            if (value is not MemberSyntax { Target: ReferenceSyntax layoutName, Member: var member })
            { why = "along names a Line3 of a layout, as along: frame.Rail."; return null; }
            var layout = Layout(layoutName.Name.Text, owner);
            if (layout is null) { why = $"there is no Concept Struct '{layoutName.Name.Text}'."; return null; }
            var line = layout.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Name?.Text == member.Text);
            if (line is not { Type.Name.Text: "Line3", Body: not null })
            {
                var lines = layout.Body.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Line3").Select(d => d.Name?.Text).ToArray();
                why = $"'{layoutName.Name.Text}' has no Line3 '{member.Text}'." + (lines.Length == 0 ? "" : $" It has {string.Join(", ", lines)}."); return null;
            }
            var points = new Point3D[2];
            for (var end = 0; end < 2; end++)
            {
                var field = line.Body.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, end == 0 ? "From" : "To"));
                if (field is null || PointAt(field.Value, layout, owner, 0) is not { } point)
                { why = $"the {(end == 0 ? "from" : "to")} of '{layoutName.Name.Text}.{member.Text}' is not a point with three lengths."; return null; }
                points[end] = point;
            }
            return new(points[0], points[1]);
        }

        DeclarationSyntax? Layout(string name, DeclarationSyntax owner)
        {
            var named = FirmamentSyntaxTraversal.Declarations(document).Where(d => d is { Type.Name.Text: "Struct", Body: not null } && d.Name?.Text == name && d.Modifiers.Any(m => m.Name.Text == "Concept")).ToArray();
            return named.FirstOrDefault(d => Inside(owner, d)) ?? named.FirstOrDefault(document.Statements.Contains);
        }

        Point3D? PointAt(ExpressionSyntax value, DeclarationSyntax layout, DeclarationSyntax owner, int depth)
        {
            if (FirmamentSyntaxValues.Vector(value, "mm", out var v)) return v.Length == 3 && v.All(double.IsFinite) ? new(v[0], v[1], v[2]) : null;
            if (depth > 8) return null;
            var (home, name) = value switch
            {
                ReferenceSyntax here => (layout, here.Name.Text),
                MemberSyntax { Target: ReferenceSyntax other } there => (Layout(other.Name.Text, owner), there.Member.Text),
                _ => (null, null),
            };
            if (home is null) return null;
            var point = home.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Point3" && d.Name?.Text == name);
            var written = point?.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, "Position"))?.Value ?? point?.Initializer
                ?? home.Body.Statements.OfType<FieldSyntax>().Where(f => f.Name.Text == name).Select(f => f.Value is TypedValueSyntax typed ? typed.Value : f.Value).FirstOrDefault();
            return written is null ? null : PointAt(written, home, owner, depth + 1);
        }
    }
}

/// <summary>Reads the parts of a Welded contact that decide a shape: which ends, which cut, which member runs through.</summary>
internal static class AssemblyWeld
{
    internal sealed record Reading(string A, string B, AssemblyWeldSource Source);

    internal static bool IsContact(DeclarationSyntax d) => d is { Type.Name.Text: "Interface", Body: not null }
        && d.Type.Arguments is [{ Name: null, Default: null, Value: ReferenceSyntax { Name.Text: "Contact" } }];

    /// <summary>Null when the contact is not Welded, or is malformed and said so.</summary>
    internal static Reading? Read(DeclarationSyntax contact, string? root, Action<string, string, FirmamentV2SourceSpan> error)
    {
        var fields = contact.Body!.Statements.OfType<FieldSyntax>().ToArray(); var name = contact.Name?.Text;
        ExpressionSyntax? Field(string key) => fields.FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, key))?.Value;
        if (FirmamentSyntaxValues.Reference(Field("Kind")) != nameof(AssemblyContactKind.Welded)) return null;
        // A path may start with the assembly's own name or not.
        string? Path(ExpressionSyntax? value) => FirmamentSyntaxValues.Reference(value) is not { } path ? null : root is not null && path.StartsWith(root + ".", StringComparison.Ordinal) ? path[(root.Length + 1)..] : path;
        if (Path(Field("A")) is not { } a || Path(Field("B")) is not { } b) return null;
        AssemblyEndCutKind? cut = null;
        if (Field("Cut") is { } how)
        {
            if (FirmamentSyntaxValues.Reference(how) is nameof(AssemblyEndCutKind.Miter) or nameof(AssemblyEndCutKind.Butt) or nameof(AssemblyEndCutKind.Cope)) cut = Enum.Parse<AssemblyEndCutKind>(FirmamentSyntaxValues.Reference(how)!);
            else { error("cut-invalid", $"Contact '{name}' takes cut: Miter, cut: Butt or cut: Cope. Leave it out when the parts already meet.", how.Span); return null; }
        }
        var primary = Path(Field("Primary"));
        if (Field("Primary") is { } stated && (primary is null || cut is not (AssemblyEndCutKind.Butt or AssemblyEndCutKind.Cope)))
        { error("primary-invalid", $"Contact '{name}': primary names the member that runs through a cut: Butt or Cope.", stated.Span); return null; }
        AssemblyWeldKind? kind = null; double? size = null;
        if (Field("Weld") is { } weld)
        {
            if (weld is CallSyntax { Target: ReferenceSyntax { Name.Text: nameof(AssemblyWeldKind.Fillet) }, Arguments: [{ Name: null, Value: var leg }] }
                && FirmamentSyntaxValues.TryMeasure(leg, "mm", out var mm) && double.IsFinite(mm) && mm > 0) (kind, size) = (AssemblyWeldKind.Fillet, mm);
            else if (weld is ReferenceSyntax { Name.Text: nameof(AssemblyWeldKind.Butt) }) kind = AssemblyWeldKind.Butt;
            else { error("weld-invalid", $"Contact '{name}' takes weld: Fillet(4mm), with the leg of the fillet, or weld: Butt.", weld.Span); return null; }
        }
        return new(a, b, new(cut, primary, kind, size));
    }
}
