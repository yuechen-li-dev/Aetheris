using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>A named set of a part's faces. <see cref="Selectors"/> are the selectors an author would otherwise write:
/// <c>Plate.face(-X)</c>, or <c>Plate.Pin</c> for the faces of a feature.</summary>
public sealed record FirmamentNamedRegion(string Owner, string Name, string Body, IReadOnlyList<string> Selectors, FirmamentV2SourceSpan? SourceSpan)
{
    /// <summary>How Pmi names the target: <c>face(-X)</c>, <c>Pin</c>, or <c>face(Body.Side("profile:..."))</c>.</summary>
    internal string Local(int index) => Selectors[index].StartsWith(Body + ".Side(", StringComparison.Ordinal) ? $"face({Selectors[index]})" : Selectors[index][(Body.Length + 1)..];
}

/// <summary>
/// Binds <c>Region Name { faces: [...] }</c> and <c>Region Name { feature: Body.Hole }</c> in a Model or Struct. A Region
/// names faces and never changes geometry, so it is resolved here, its declaration is blanked, and a Pmi target that names
/// it is replaced by the selector it stands for. No later owner sees the construct.
/// </summary>
public static class NamedRegionAuthoring
{
    internal const string Prefix = "firmament-region-";

    public sealed record Result(string Source, IReadOnlyList<FirmamentNamedRegion> Regions,
        IReadOnlyDictionary<string, string> Datums, IReadOnlyList<FirmamentV2ValidationDiagnostic> Diagnostics)
    { public IReadOnlyList<FirmamentThreadCallout> Threads { get; init; } = []; }

    /// <summary>Null when the source declares no Region.</summary>
    internal static Result? Bind(string source, string authoredSource)
    {
        if (!source.Contains("Region", StringComparison.Ordinal) && !source.Contains("Thread", StringComparison.Ordinal)) return null;
        var result = Resolve(source, authoredSource);
        return result.Regions.Count == 0 && result.Diagnostics.Count == 0 && result.Threads.Count == 0 ? null : result;
    }

    /// <summary>Also reports the target of every Pmi Datum, for consumers that accept <c>Datum(A)</c>.</summary>
    public static Result Resolve(string source, string authoredSource)
    {
        var syntax = FirmamentSyntaxParser.Parse(source).Document;
        FirmamentSyntaxOrigins? origins = null;
        var diagnostics = new List<FirmamentV2ValidationDiagnostic>();
        var edits = new List<(FirmamentV2SourceSpan Span, string Text)>();
        var regions = new List<FirmamentNamedRegion>(); var threads = new List<FirmamentThreadCallout>();
        var datums = new Dictionary<string, string>(StringComparer.Ordinal);

        FirmamentV2SourceSpan? Original(FirmamentV2SourceSpan span) =>
            (origins ??= new(FirmamentSyntaxParser.Parse(authoredSource).Document, syntax)).Find(span);
        void Error(string code, string message, FirmamentV2SourceSpan span)
        {
            var location = Original(span);
            diagnostics.Add(new(Prefix + code, "error", message) { SourceSpan = location, IsOriginalSource = location is not null, Stage = "Region binding" });
        }

        foreach (var root in syntax.Statements.OfType<DeclarationSyntax>().Where(IsPart))
            BindPart(root, new Dictionary<string, FirmamentNamedRegion>(StringComparer.Ordinal));

        // Each Model or Struct owns its Regions, so sibling parts can reuse a name. A nested Struct also sees the names around
        // it, and a Region or Pmi record sees the bodies of the Structs inside its part. Returns every Region of the subtree.
        IReadOnlyList<FirmamentNamedRegion> BindPart(DeclarationSyntax part, IReadOnlyDictionary<string, FirmamentNamedRegion> outer)
        {
            var own = part.Body!.Statements.OfType<DeclarationSyntax>().ToArray();
            var members = Subtree(part).ToArray();
            var bodies = members.Where(d => d.Name is not null && IsBody(d)).ToLookup(d => d.Name!.Text, StringComparer.Ordinal);
            var declared = new Dictionary<string, DeclarationSyntax>(StringComparer.Ordinal);
            foreach (var region in own.Where(IsRegion))
            {
                edits.Add((region.Span, new string(source.AsSpan(region.Span.Start, region.Span.Length).ToArray().Select(c => c is '\r' or '\n' ? c : ' ').ToArray())));
                if (region.Name is null || region.Body is null || region.Type.Arguments.Count > 0 || region.Clauses.Count > 0 || region.Parameters.Count > 0
                    || region.Initializer is not null || region.Annotation is not null || region.Modifiers.Count > 0)
                    Error("declaration", "Write Region Name { faces: [Body.face(-X)] } or Region Name { feature: Body.Hole }.", region.Span);
                else if (own.Any(d => IsBody(d) && d.Name?.Text == region.Name.Text) || !declared.TryAdd(region.Name.Text, region))
                    Error("duplicate", $"'{region.Name.Text}' names more than one Region or body in this part.", region.Span);
            }
            var bound = new Dictionary<string, FirmamentNamedRegion?>(StringComparer.Ordinal);
            var active = new HashSet<string>(StringComparer.Ordinal);
            var visible = new Dictionary<string, FirmamentNamedRegion>(outer, StringComparer.Ordinal);
            foreach (var name in declared.Keys)
                if (Named(name) is { } region) visible[name] = region;
                else visible.Remove(name);
            var result = declared.Keys.Select(name => bound[name]).OfType<FirmamentNamedRegion>().ToList();
            regions.AddRange(result);
            var nested = own.Where(d => d.Type.Name.Text == "Struct" && IsPart(d)).SelectMany(d => BindPart(d, visible)).ToArray();
            result.AddRange(nested);
            BindThreads(own, part.Name?.Text ?? "", name =>
                (declared.ContainsKey(name) ? bound[name] : visible.GetValueOrDefault(name) ?? (nested.Where(r => r.Name == name).ToArray() is [var inner] ? inner : null)) is { } region ? region.Selectors
                : bodies.Select(b => b.Key).Where(b => Features(b).Contains(name, StringComparer.Ordinal)).ToArray() is [var host] ? [host + "." + name] : null);
            BindTargets();
            return result;

            FirmamentNamedRegion? Named(string name)
            {
                if (!declared.TryGetValue(name, out var region)) return outer.GetValueOrDefault(name);
                if (bound.TryGetValue(name, out var known)) return known;
                if (!active.Add(name)) { Error("cycle", $"Region '{name}' contains itself through another Region.", region.Span); return null; }
                var value = Bound(region);
                active.Remove(name);
                return bound[name] = value;
            }

            FirmamentNamedRegion? Bound(DeclarationSyntax region)
            {
                var name = region.Name!.Text; var fields = region.Body!.Statements.OfType<FieldSyntax>().ToArray();
                if (fields.Length != region.Body.Statements.Count || fields is not [var field]
                    || !(FirmamentSyntaxFields.SameField(field.Name.Text, "Faces") || FirmamentSyntaxFields.SameField(field.Name.Text, "Feature")))
                {
                    Error("fields", $"Region '{name}' takes exactly one of faces: [...] or feature: Body.Hole.", region.Span);
                    return null;
                }
                var selectors = new List<string>();
                if (FirmamentSyntaxFields.SameField(field.Name.Text, "Feature"))
                {
                    if (field.Value is not MemberSyntax { Target: ReferenceSyntax body, Member: var feature } || !KnownBody(body.Name.Text, field.Value)) return Invalid();
                    // A Pattern stands for every hole that it makes, which are named Holes_B0 and so on.
                    var patterns = Modifications(body.Name.Text).SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? []).Where(d => d.Type.Name.Text == "Pattern").Select(d => d.Name?.Text).OfType<string>().ToArray();
                    if (patterns.Contains(feature.Text, StringComparer.Ordinal)) selectors.Add(body.Name.Text + "." + feature.Text + "_*");
                    else if (!Features(body.Name.Text).Contains(feature.Text, StringComparer.Ordinal) && !patterns.Any(p => feature.Text.StartsWith(p + "_", StringComparison.Ordinal)))
                    {
                        Error("feature-unknown", $"Region '{name}' names '{body.Name.Text}.{feature.Text}', which is not a Hole, Slot, Pocket or Pattern of '{body.Name.Text}'.", field.Value.Span);
                        return null;
                    }
                    else selectors.Add(body.Name.Text + "." + feature.Text);
                    FirmamentNamedRegion? Invalid()
                    {
                        if (!diagnostics.Any(d => d.Code == Prefix + "body-unknown")) Error("feature", $"Region '{name}' needs feature: Body.Name.", field.Value.Span);
                        return null;
                    }
                }
                else
                {
                    var items = field.Value is SequenceSyntax { Kind: SequenceKind.List } list ? list.Items.Select(i => i.Value).ToArray() : [field.Value];
                    if (items.Length == 0) { Error("empty", $"Region '{name}' names no faces.", field.Value.Span); return null; }
                    foreach (var item in items)
                    {
                        if (item is ReferenceSyntax other && (declared.ContainsKey(other.Name.Text) || outer.ContainsKey(other.Name.Text)))
                        {
                            if (Named(other.Name.Text) is not { } included) return null;
                            selectors.AddRange(included.Selectors);
                        }
                        else if (Face(source, item) is { } face)
                        {
                            if (!KnownBody(face.Body, item)) return null;
                            selectors.Add($"{face.Body}.{face.Side}");
                        }
                        else
                        {
                            Error("face", $"Region '{name}' takes faces such as Body.face(-X), Body.face(Cap.Top) or Body.face(Stem.Wall) for the operations of a Compose, Body.Side(\"profile:Outline.Outer.South\"), Body.face(#170) on an imported body, or another Region.", item.Span);
                            return null;
                        }
                    }
                }
                var distinct = selectors.Distinct(StringComparer.Ordinal).ToArray();
                var owners = distinct.Select(s => s[..s.IndexOf('.')]).Distinct(StringComparer.Ordinal).ToArray();
                if (owners.Length > 1) { Error("body-mixed", $"Region '{name}' names faces of more than one body: {string.Join(", ", owners)}.", region.Span); return null; }
                return new(part.Name?.Text ?? "", name, owners[0], distinct, Original(region.Span));
            }

            bool KnownBody(string body, ExpressionSyntax at)
            {
                if (bodies.Contains(body)) return true;
                Error("body-unknown", $"'{body}' is not a body of this part.", at.Span);
                return false;
            }

            IEnumerable<DeclarationSyntax> Modifications(string body) => bodies[body].Concat(members.Where(d => d.Type.Name.Text is "Modify" or "modify" && d.Name?.Text == body));
            IEnumerable<string> Features(string body) => Modifications(body).SelectMany(Holes);

            void BindTargets()
            {
                foreach (var record in own.Where(d => d.Type.Name.Text is "Pmi" or "pmi").SelectMany(d => d.Body?.Statements.OfType<DeclarationSyntax>() ?? []).Where(d => d.Type.Name.Text != "Thread"))
                    foreach (var field in record.Body?.Statements.OfType<FieldSyntax>() ?? [])
                    {
                        if (!new[] { "Target", "TargetA", "TargetB" }.Any(n => FirmamentSyntaxFields.SameField(field.Name.Text, n))) continue;
                        var target = FaceText(source, field.Value) ?? FirmamentSyntaxValues.Reference(field.Value);
                        if (field.Value is ReferenceSyntax reference)
                        {
                            var name = reference.Name.Text;
                            var matches = declared.ContainsKey(name) || visible.ContainsKey(name) ? [visible.GetValueOrDefault(name)] : nested.Where(r => r.Name == name).ToArray();
                            if (matches is [null]) continue;   // already reported at its declaration
                            if (matches.Length > 1)
                            {
                                Error("ambiguous", $"'{name}' is a Region of {string.Join(" and ", matches.Select(r => r!.Owner))}. Give them different names, or place the Pmi inside the part it describes.", field.Value.Span);
                                continue;
                            }
                            if (matches is [{ } region])
                            {
                                if (region.Selectors.Count > 1)
                                {
                                    Error("target-multiple", $"{record.Type.Name.Text} '{record.Name?.Text}' needs one face or feature; Region '{region.Name}' has {region.Selectors.Count}.", field.Value.Span);
                                    continue;
                                }
                                target = region.Local(0);
                                edits.Add((field.Value.Span, target));
                            }
                        }
                        if (record.Type.Name.Text is "Datum" or "datum" && record.Name is not null && target is not null) datums.TryAdd(record.Name.Text, target);
                    }
            }
        }
        // The Pmi of a Template stands beside the part that it made.
        BindThreads(syntax.Statements.OfType<DeclarationSyntax>().ToArray(), "", name => regions.Where(r => r.Name == name).ToArray() is [var region] ? region.Selectors
            : FirmamentSyntaxTraversal.Declarations(syntax).Where(d => d.Type.Name.Text is "Modify" or "modify" && d.Name is not null && Holes(d).Contains(name, StringComparer.Ordinal)).ToArray() is [var host] ? [host.Name!.Text + "." + name] : null);
        foreach (var edit in edits.OrderByDescending(edit => edit.Span.Start))
            source = source.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.Text);
        return new(source, regions, datums, diagnostics) { Threads = threads };

        // A thread is a note that knows its size. It leaves the source here and comes back on the finished body.
        void BindThreads(IReadOnlyList<DeclarationSyntax> own, string owner, Func<string, IReadOnlyList<string>?> wall)
        {
            foreach (var pmi in own.Where(d => d.Type.Name.Text is "Pmi" or "pmi" && d.Body is not null))
            {
                var found = pmi.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Thread").ToArray();
                if (found.Length == 0) continue;
                foreach (var span in found.Length == pmi.Body.Statements.Count ? [pmi.Span] : found.Select(d => d.Span).ToArray())
                    edits.Add((span, new string(source.AsSpan(span.Start, span.Length).ToArray().Select(c => c is '\r' or '\n' ? c : ' ').ToArray())));
                foreach (var record in found) if (Thread(record, owner, wall) is { } thread) threads.Add(thread);
            }
        }

        FirmamentThreadCallout? Thread(DeclarationSyntax record, string owner, Func<string, IReadOnlyList<string>?> wall)
        {
            string[] admitted = ["Target", "Diameter", "Pitch", "Class", "Designation", "Length"]; var name = record.Name?.Text ?? "";
            FieldSyntax? Field(string n) => record.Body?.Statements.OfType<FieldSyntax>().FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, n));
            double? Length(string n) => Field(n) is { } f && FirmamentNumericEvaluation.TryEvaluate(f.Value, out var v) && v.Unit == "mm" && double.IsFinite(v.Number) && v.Number > 0 ? v.Number : null;
            bool Text(string n, out string? value) { value = null; if (Field(n) is not { } f) return true; if (f.Value is not LiteralSyntax { Kind: LiteralKind.String } text) return false; value = text.Raw.Trim('"'); return value.Length > 0; }
            if (name.Length == 0 || record.Body is null || record.Body.Statements.Any(s => s is not FieldSyntax f || !admitted.Any(n => FirmamentSyntaxFields.SameField(f.Name.Text, n)))
                || Length("Diameter") is not { } diameter || Length("Pitch") is not { } pitch || !Text("Class", out var grade) || !Text("Designation", out var designation) || Field("Length") is not null && Length("Length") is null || Field("Target") is not { } target)
            { Error("thread", $"Write Thread {(name.Length == 0 ? "Name" : name)} {{ target: Shank; diameter: 8mm; pitch: 1.25mm; class: \"6g\" }}. designation: \"1/4-20 UNC\" replaces the metric size, and length: 20mm is how much of the wall has a full thread.", record.Span); return null; }
            var selectors = new List<string>();
            foreach (var item in target.Value is SequenceSyntax { Kind: SequenceKind.List } list ? list.Items.Select(i => i.Value).ToArray() : [target.Value])
            {
                if (item is ReferenceSyntax reference && wall(reference.Name.Text) is { } named) selectors.AddRange(named);
                else { Error("thread-target", $"Thread '{name}' needs target: a Region or a Hole of this part, or a list of them.", item.Span); return null; }
            }
            if (selectors.Select(s => s[..s.IndexOf('.')]).Distinct(StringComparer.Ordinal).Count() != 1) { Error("thread-target", $"Thread '{name}' names walls of more than one body.", target.Value.Span); return null; }
            return new(name, owner, selectors[0][..selectors[0].IndexOf('.')], selectors.Distinct(StringComparer.Ordinal).ToArray(), diameter, pitch, grade, designation, Length("Length"));
        }
    }

    private static IEnumerable<string> Holes(DeclarationSyntax owner) => (owner.Body?.Statements.OfType<DeclarationSyntax>() ?? [])
        .Where(d => d.Type.Name.Text is "Hole" or "hole" or "Slot" or "Pocket").Select(d => d.Name?.Text).OfType<string>();

    private static bool IsPart(DeclarationSyntax d) => d.Type.Name.Text is "Model" or "Struct" && d.Body is not null && d.Modifiers.All(m => m.Name.Text is not ("Concept" or "Template"));

    private static IEnumerable<DeclarationSyntax> Subtree(DeclarationSyntax part) => part.Body!.Statements.OfType<DeclarationSyntax>()
        .SelectMany(d => d.Type.Name.Text == "Struct" && IsPart(d) ? Subtree(d).Prepend(d) : [d]);

    /// <summary>The bodies a part declares, in its own or a nested Struct.</summary>
    internal static IReadOnlyList<string> Bodies(string source, string owner) => FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document)
        .Where(d => IsPart(d) && d.Name?.Text == owner).SelectMany(Subtree).Where(d => d.Name is not null && IsBody(d)).Select(d => d.Name!.Text).ToArray();

    /// <summary>The bodies a source declares, in or out of a Model.</summary>
    internal static IReadOnlyList<string> Bodies(string source) => FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document)
        .Where(d => d.Name is not null && IsBody(d)).Select(d => d.Name!.Text).Distinct(StringComparer.Ordinal).ToArray();

    private static bool IsRegion(DeclarationSyntax d) => d.Type.Name.Text == "Region";
    private static bool IsBody(DeclarationSyntax d) => d.Type.Name.Text is "Compose" or "Extrude" or "Revolve" or "InlineStep" or "solid" || FirmamentV2Parser.IsPrimitiveDeclaration(d);

    /// <summary>The body and the selector inside it: <c>face(-X)</c>, or <c>Side("profile:...")</c>.</summary>
    private static (string Body, string Side)? Face(string source, ExpressionSyntax expression) => expression switch
    {
        CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax body, Member.Text: "face" or "Face" }, Arguments: [{ Name: null } argument] }
            when Side(source, argument) is { } side => (body.Name.Text, $"face({side})"),
        CallSyntax { Target: MemberSyntax { Target: ReferenceSyntax body, Member.Text: "Side" }, Arguments: [{ Name: null, Value: LiteralSyntax { Kind: LiteralKind.String } profile }] }
            => (body.Name.Text, $"Side({profile.Raw})"),
        _ => null,
    };

    private static string? FaceText(string source, ExpressionSyntax expression) =>
        expression is CallSyntax { Target: ReferenceSyntax { Name.Text: "face" or "Face" }, Arguments: [{ Name: null } argument] } && Side(source, argument) is { } side ? $"face({side})" : null;

    // Read from the text: a STEP entity such as #170 is not a reference expression. Cap.Top is a face of the operation Cap.
    private static string? Side(string source, ArgumentSyntax argument) => source.Substring(argument.Span.Start, argument.Span.Length).Trim() is var text
        && (text is "+X" or "-X" or "+Y" or "-Y" or "+Z" or "-Z" || text.StartsWith('#') && text.Length > 1 && text.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0
            || argument.Value is MemberSyntax { Target: ReferenceSyntax }) ? text : null;
}
