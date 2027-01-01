using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using System.Text;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary>
/// Bounded, case-only aliases at vocabulary positions. Schema identities and
/// authored symbols remain case-sensitive. Unknown scopes are left alone.
/// </summary>
public static class FirmamentSourceSpelling
{
    private sealed record Scope(string Owner, bool AuthoredData, int Parentheses, int Angles);
    private static readonly Dictionary<string, Dictionary<string, string>> AdditionalFields = CreateAdditionalFields();
    /// <summary>What one compiler invocation shares across its work, including work it runs on other threads: the
    /// context flows with the invocation's execution context, not with a thread.</summary>
    private sealed class CompilationState
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> NormalizedSources = new(StringComparer.Ordinal);
        public readonly System.Collections.Concurrent.ConcurrentDictionary<(string Kind, string Source, object? Key), object> Memo = new();
    }
    private static readonly AsyncLocal<CompilationState?> compilation = new();
    private static string? CanonicalLink(string text) => text switch
    {
        "As" or "as" => "As",
        "Using" or "using" => "Using",
        "On" or "on" => "On",
        "Over" or "over" => "Over",
        "Include" or "include" => "Include",
        "Expose" or "expose" => "Expose",
        "Bind" or "bind" => "Bind",
        "From" or "from" => "From",
        "To" or "to" => "To",
        _ => null
    };

    /// <summary>Shares pure spelling rewrites and once-per-compilation derivations during a compiler invocation,
    /// including nested part builds and work it runs on other threads. The outermost call releases them on exit.</summary>
    public static T WithinCompilation<T>(Func<T> compile)
    {
        ArgumentNullException.ThrowIfNull(compile);
        if (compilation.Value is not null) return compile();
        return WithinIsolatedCompilation(compile);
    }

    // A sibling template can inherit an enclosing compilation via AsyncLocal.
    // Its binder and any memoized derivations belong only to that specialization.
    internal static T WithinIsolatedCompilation<T>(Func<T> compile)
    {
        var previous = compilation.Value;
        compilation.Value = new();
        try { return compile(); }
        finally { compilation.Value = previous; }
    }

    /// <summary>
    /// Derives a value from source text once per compiler invocation. A derivation that depends on mutable compile-time
    /// state passes that state's instance as <paramref name="key"/>; outside a compilation nothing is kept.
    /// </summary>
    internal static T Memoize<T>(string kind, string source, object? key, Func<T> derive) where T : class
    {
        var memo = compilation.Value?.Memo;
        if (memo is null) return derive();
        if (memo.TryGetValue((kind, source, key), out var cached)) return (T)cached;
        // Work that may run concurrently never derives through compile-time state; if two threads did race here,
        // both would derive the same value and the first stored wins.
        return (T)memo.GetOrAdd((kind, source, key), derive());
    }

    public static string PreferredField(string name) => FieldSpelling.Preferred(name);

    public static string Normalize(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var memo = compilation.Value?.NormalizedSources;
        if (memo is null) return Rewrite(source, preferred: false);
        if (memo.TryGetValue(source, out var normalized)) return normalized;
        normalized = memo.GetOrAdd(source, Rewrite(source, preferred: false));
        // Normalizing is idempotent, so the result is its own normal form: passes that normalize again get it free.
        memo.TryAdd(normalized, normalized);
        return normalized;
    }
    public static string Prefer(string source) => Rewrite(source, preferred: true);

    private static string Rewrite(string source, bool preferred)
    {
        ArgumentNullException.ThrowIfNull(source);
        var tokens = FirmamentLanguageAnalysisService.Lex(source).Where(t => t.Shape != "comment").ToArray();
        var syntax = FirmamentSyntaxParser.Parse(source).Document;
        var matchPositions = FirmamentSyntaxTraversal.Expressions(syntax).OfType<MatchSyntax>().Select(m => m.Span.Start).ToHashSet();
        var authoredNames = FirmamentSyntaxTraversal.Declarations(syntax).Where(d => d.Name is not null).Select(d => d.Name!.Span.Start).ToHashSet();
        var endpointPositions = new Dictionary<int, string>();
        foreach (var trace in FirmamentSyntaxTraversal.Expressions(syntax).OfType<TraceSyntax>())
        {
            Endpoint(trace.From, "From"); Endpoint(trace.To, "To");
            void Endpoint(ExpressionSyntax? endpoint, string canonical)
            {
                if (endpoint is null) return;
                var token = tokens.LastOrDefault(t => t.Start >= trace.Source.Span.Start + trace.Source.Span.Length && t.Start < endpoint.Span.Start
                    && CanonicalLink(t.Text) == canonical);
                if (token is not null) endpointPositions[token.Start] = canonical;
            }
        }
        // A semicolon-free Static before a Template is outside its header.
        // Use the parser's boundary so the preceding data declaration cannot
        // suppress vocabulary normalization (including expose) inside the part.
        var templateBodies = new Dictionary<int, string>();
        var symmetryFields = new Dictionary<int, string>();
        foreach (var declaration in FirmamentSyntaxTraversal.Declarations(syntax))
        {
            if (declaration.Body is { } body && declaration.Modifiers.Any(m => m.Name.Text == "Template"))
                templateBodies[body.Span.Start] = declaration.Type.Name.Text;
            foreach (var clause in declaration.Clauses.Where(c => c.Kind == ClauseKind.From)) endpointPositions[clause.Span.Start] = "From";
            foreach (var field in declaration.Body?.Statements.OfType<FieldSyntax>() ?? [])
                if (SemanticSymmetryAuthoring.FieldsFor(declaration).FirstOrDefault(name => FirmamentSyntaxFields.SameField(field.Name.Text, name)) is { } canonical)
                    symmetryFields[field.Name.Span.Start] = canonical;
        }
        var aliasPositions = tokens.Any(t => t.Text is "As" or "as") ? FirmamentSyntaxTraversal
            .Expressions(FirmamentSyntaxParser.Parse(source).Document)
            .OfType<AliasSyntax>()
            .Select(alias => tokens.LastOrDefault(t => t.Start < alias.Name.Span.Start && t.Start >= alias.Value.Span.Start + alias.Value.Span.Length && t.Text is "As" or "as")?.Start)
            .Where(position => position.HasValue).Select(position => position!.Value).ToHashSet() : [];
        var output = new StringBuilder(source);
        // A lowercase root with native V2 contents is a case-only compatibility
        // alias. Historical solid/modify documents retain
        // their explicit compatibility grammar.
        foreach (var root in syntax.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "model" && d.Body is not null))
        {
            var legacy = root.Body!.Statements.Any(s => s is DeclarationSyntax d
                && d.Type.Name.Text is "solid" or "modify" or "region" or "cut");
            if (legacy) continue;
            var span = root.Type.Name.Span;
            output[span.Start] = 'M';
        }
        var scopes = new Stack<Scope>();
        var parentheses = 0;
        var angles = 0;
        for (var i = 0; i < tokens.Length; i++)
        {
            var t = tokens[i];
            // Assembly's XML-shaped occurrence scopes are independent of braces.
            if (t.Text == "<" && i + 1 < tokens.Length && tokens[i + 1].Text is "Part" or "Assembly")
            {
                var kind = tokens[i + 1].Text;
                var depth = 1;
                var tagEnd = i + 1;
                while (++tagEnd < tokens.Length && depth > 0)
                {
                    if (tokens[tagEnd].Text == "<") depth++;
                    else if (tokens[tagEnd].Text == ">") depth--;
                }
                tagEnd--;
                // Do not rewrite named generic arguments inside the tag.
                i = tagEnd;
                scopes.Push(new(kind, false, parentheses, angles));
                continue;
            }
            if (t.Text == "<" && i + 2 < tokens.Length && tokens[i + 1].Text == "/" && tokens[i + 2].Text is "Part" or "Assembly")
            {
                if (scopes.Count > 0) scopes.Pop();
                while (i < tokens.Length && tokens[i].Text != ">") i++;
                continue;
            }
            if (t.Text == "(") parentheses++;
            else if (t.Text == ")") parentheses--;
            else if (t.Text == "<") angles++;
            else if (t.Text == ">" && angles > 0) angles--;
            if (t.Text == "{")
            {
                var owner = templateBodies.TryGetValue(t.Start, out var template) ? template : BlockOwner(tokens, i);
                var authored = (scopes.TryPeek(out var parent) && parent.AuthoredData) || owner is "Record" or "Static" or "Table" or "Stations" or "Legacy";
                // Appearance overrides inherit the material owner's admitted fields.
                if (owner == "with" && scopes.TryPeek(out parent) && parent.Owner is "Part" or "Assembly") owner = "Material";
                // A bound route parameter name is authored; its site fields belong to Bind.
                if (!KnownOwner(owner) && scopes.TryPeek(out parent) && parent.Owner == "Bind") owner = "RouteSite";
                scopes.Push(new(owner, authored, parentheses, angles));
                continue;
            }
            if (t.Text == "}") { if (scopes.Count > 0) scopes.Pop(); continue; }
            if (t.Shape != "identifier") continue;
            if (matchPositions.Contains(t.Start))
            {
                var keyword = preferred ? "match" : "Match";
                for (var c = 0; c < t.Length; c++) output[t.Start + c] = keyword[c];
                continue;
            }
            if (scopes.Any(s => s.AuthoredData)) continue;
            var fieldPosition = i + 1 < tokens.Length && tokens[i + 1].Text == ":";
            string? canonical = null;
            if (fieldPosition && symmetryFields.TryGetValue(t.Start, out var symmetryField)) canonical = symmetryField;
            else if (!fieldPosition && endpointPositions.TryGetValue(t.Start, out var endpointWord)) canonical = endpointWord;
            else if (fieldPosition && scopes.TryPeek(out var scope) && parentheses == scope.Parentheses && angles == scope.Angles)
                canonical = FirmamentSchemaSpellings.CanonicalField(scope.Owner, t.Text)
                    ?? AdditionalFields.GetValueOrDefault(scope.Owner)?.GetValueOrDefault(t.Text);
            else if (!fieldPosition && (i == 0 || tokens[i - 1].Text != ".") && CanonicalLink(t.Text) is { } link)
            {
                // Positive linking positions only; never convert a value/reference.
                if (link == "As" ? aliasPositions.Contains(t.Start) : IsLink(tokens, i, link))
                    canonical = link;
            }
            if (authoredNames.Contains(t.Start)) canonical = null;
            if (canonical is null) continue;
            var spelling = preferred ? PreferredField(canonical) : canonical;
            // All supported spelling aliases retain spans (important for diagnostics).
            if (spelling.Length != t.Length) throw new InvalidOperationException("Vocabulary alias changed a source span.");
            for (var c = 0; c < t.Length; c++) output[t.Start + c] = spelling[c];
        }
        return output.ToString();
    }

    private static bool IsLink(FirmamentLanguageAnalysisService.Lexeme[] tokens, int i, string word)
    {
        var next = i + 1 < tokens.Length ? tokens[i + 1] : null;
        if (word == "Include") return next?.Shape == "string";
        if (word is "Expose" or "Bind") return next?.Text == "{";
        if (next?.Shape != "identifier") return false;
        var start = i - 1;
        while (start >= 0 && tokens[start].Text is not ("{" or "}" or ";")) start--;
        var header = tokens[(start + 1)..i].Select(t => t.Text).ToArray();
        return word switch
        {
            "Using" => header.Contains("Profile"),
            "On" => header.Length >= 3 && header[^3] == "Concept" && header[^2] == "Struct",
            "Over" => header.Length >= 2 && header[^2] == "Pattern",
            _ => false
        };
    }

    private static string BlockOwner(FirmamentLanguageAnalysisService.Lexeme[] tokens, int open)
    {
        if (open == 0) return "";
        var boundary = open - 1;
        while (boundary >= 0 && tokens[boundary].Text is not ("{" or "}" or ";")) boundary--;
        var header = tokens[(boundary + 1)..open];
        // Historical lowercase documents have a distinct grammar (not merely
        // different casing). Keep their complete scopes with that owner.
        if (header.Any(t => t.Text is "model" or "solid" or "modify" or "feature")) return "Legacy";
        if (header.Any(t => t.Text == "Static")) return "Static";
        if (header.Any(t => t.Text == "Record")) return "Record";
        if (header.Any(t => t.Text is "Over" or "over") && header.Any(t => t.Text == "Pattern")) return "Pattern";
        if (header.Any(t => t.Text == "Mate")) return "Mate";
        if (tokens[open - 1].Text == ":") return open >= 2 ? CanonicalOwner(tokens[open - 2].Text) : "";
        var end = open - 1;
        if (end > 0 && tokens[end].Shape == "identifier" && tokens[end - 1].Text == ">")
        {
            var generic = end - 1;
            var depth = 1;
            while (generic > 0 && depth > 0)
            {
                generic--;
                if (tokens[generic].Text == ">") depth++;
                else if (tokens[generic].Text == "<") depth--;
            }
            if (depth == 0 && generic > 0 && tokens[generic - 1].Shape == "identifier")
                return CanonicalOwner(tokens[generic - 1].Text);
            // A bare Placement after an XML occurrence tag is not a generic declaration.
        }
        if (end > 0 && tokens[end].Shape == "identifier" && KnownOwner(tokens[end - 1].Text))
            return tokens[end - 1].Text; // named construct, even if its name resembles vocabulary
        var last = CanonicalOwner(tokens[end].Text);
        if (KnownOwner(last) && end > 0 && tokens[end - 1].Shape == "identifier" && tokens[end - 1].Text != "return")
            return tokens[end - 1].Text; // unknown owner with a vocabulary-shaped authored name
        if (KnownOwner(last) || last is "Record" or "Static" or "Table" or "Stations" or "with") return last;
        if (tokens[end].Shape == "identifier") end--; // authored name
        if (end >= 0 && tokens[end].Text == ">")
        {
            var depth = 1;
            while (end > 0 && depth > 0)
            {
                end--;
                if (tokens[end].Text == ">") depth++;
                else if (tokens[end].Text == "<") depth--;
            }
            end--;
        }
        var owner = end >= 0 ? CanonicalOwner(tokens[end].Text) : "";
        if (owner == "Pattern" && end > 0 && tokens[end - 1].Text == "Linear") return "Linear";
        if (owner == "Sites" && end > 0 && tokens[end - 1].Text == "Linear") return "Linear";
        // Static name: Type { ... } and Profile name using Layout { ... }.
        if (end >= 1 && tokens[end].Text == ":" && end >= 2 && tokens[end - 2].Text == "Static") return "Static";
        if (end >= 2 && tokens[end].Text is "Using" or "using" && tokens[end - 2].Text == "Profile") return "Profile";
        return owner;
    }

    private static string CanonicalOwner(string text) => CanonicalLink(text) ??
        (text == "rotateLocal" ? "RotateLocal" : text);

    private static bool KnownOwner(string owner) =>
        FirmamentSchemaSpellings.HasOwner(owner) || AdditionalFields.ContainsKey(owner);

    private static Dictionary<string, Dictionary<string, string>> CreateAdditionalFields()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        void Add(string owners, string names)
        {
            foreach (var owner in owners.Split(' '))
            {
                if (!result.TryGetValue(owner, out var fields)) result[owner] = fields = new(StringComparer.Ordinal);
                foreach (var name in names.Split(' '))
                {
                    fields.TryAdd(name, name);
                    fields.TryAdd(PreferredField(name), name);
                }
            }
        }
        // Bounded owner vocabularies not yet projected through generated schema.
        foreach (var owner in ConceptIrResolver.SpatialFields) Add(owner.Key, string.Join(' ', owner.Value.Keys));
        Add("Model", "Units Material");
        Add("Scene", "Units");
        Add("Garment", "Fabric MeshSize");
        Add("Panel", "Profile Origin U V Grain Pin PatternIdentity WrapRadius WrapAngle WrapTopRadius WrapTopOrigin WrapTopAngle");
        Add("Fabric", "ArealDensity Thickness WarpCompliance WeftCompliance DiagonalCompliance BendCompliance");
        Add("Interface", "A B Orientation Ease Compliance");
        Add("Drape", "Figure Pose Clearance Transition");
        Add("Fitting", "On Edges Compliance ReleaseAfter");
        Add("Pose", "Figure From");
        Add("Joint", "Flexion Abduction Twist");
        Add("PoseTransition", "From To Duration Easing");
        Add("FigureFit", "Figure Pose ChestHeight HipHeight");
        Add("Assembly Subassembly", "Anchor Provenance Appearance");
        Add("Part Occurrence", "Material Appearance");
        Add("Plane DatumPlane", "Origin Normal Up From Offset RotateLocal Clocking");
        Add("DatumFrame", "On At X From TranslateLocal RotateLocal Normal Up");
        Add("Point2 Point3", "Position");
        Add("Axis Axis2 Line3", "Origin Direction Start End Reference");
        Add("Circle2", "Center Radius");
        Add("Rect2 RoundedRect2 Oval2", "Center Size Radius");
        Add("Polygon2", "Vertices");
        Add("Curve2", "From On Scale Pivot Translate Rotate Parameter Domain Representation MaxDeviation Closed Periodic");
        Add("Surface", "Parameters DomainU DomainV From On Representation MaxDeviation");
        Add("Curve3", "From On Parameter Domain Representation MaxDeviation Closed Periodic");
        Add("CubicBezier2", "From Control1 Control2 To");
        Add("Line2", "From To");
        Add("Arc2", "Center From To");
        Add("Profile", "From");
        Add("Segment", "Trace From To Sweep");
        Add("Replace", "On Range Through Derivatives Join StartTangent EndTangent Interpolation SpanNames");
        Add("Path", "Start Heading");
        Add("Line", "Length To Turn Heading");
        Add("Arc", "Radius Turn");
        Add("Extrude Base", "Profile From To Role");
        Add("Boss Pocket", "On Profile Height Depth");
        Add("Linear", "Source Direction Count Spacing Keys Start Step");
        Add("RotateLocal", "Axis Angle");
        Add("Mate", "Interface Member At Gap Clocking Orientation Support");
        Add("Note", "Target Text");
        Add("Datum", "Target");
        Add("SurfaceFinish", "Target Parameter Roughness Process Lay");
        Add("Weld", "Between Target Type Size Length Pitch AllAround Field Process");
        Add("Region", "Faces Feature");
        Add("HoleDiameter", "Target Value Dimension Tolerance Datum DatumRefs");
        Add(string.Join(" ", Aetheris.Kernel.Core.Step242.Step242GeometricToleranceKinds.All.Select(k => k.Name)) + " Parallel Perpendicular", "Target Tolerance Datum DatumRefs Modifiers Zone");
        Add("Appearance", "Color Metallic Roughness Opacity Emissive");
        Add("Material", "Identity Appearance");
        Add("Start End Corner RouteSite", "At On Radius");
        Add("SectionChain", "Continuity Start End EndContinuity");
        Add("Loft", "Sections Solid");
        Add("Continuity", "Order");
        return result;
    }
}
