namespace Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

internal sealed partial class FirmamentDataBinding
{
    // Instance is the named, contract-bearing form of Concept Struct. Expand
    // fields in the declaring lexical scope, before template and domain binding.
    // The ordinary contract/domain checker still owns types and required fields.
    private void BindInstances(Dictionary<StatementSyntax, Scope> scopes, List<FirmamentV2ValidationDiagnostic> errors)
    {
        var instances = scopes.Keys.OfType<DeclarationSyntax>().Where(d => d.Name != null &&
            d.Type.Name.Text == "Struct" && d.Modifiers is [{ Name.Text: "Concept" }]).ToArray();
        if (instances.Length == 0) return;
        var names = instances.ToLookup(d => (scopes[d], d.Name!.Text));
        var changes = new List<Edit>();
        var resolving = new HashSet<DeclarationSyntax>(ReferenceEqualityComparer.Instance);
        var cache = new Dictionary<DeclarationSyntax, InstanceFields?>(ReferenceEqualityComparer.Instance);
        foreach (var d in instances)
        {
            bool alias = IsAlias(d);
            if (alias && d.Annotation is ReferenceSyntax type &&
                scopes[d].Resolve("type",type.Name.Text)?.Declaration.Type.Name.Text == "Record")
            {
                cache[d] = Error(d,"record",$"'{type.Name.Text}' is a Record. Use Static {d.Name!.Text}: {type.Name.Text} = {type.Name.Text} {{ ... }}.");
                continue;
            }
            if (d.Initializer is WithSyntax)
            {
                if (Resolve(d) is { } instance)
                {
                    var fields = string.Join("\n",instance.Fields.Values.Select(Slice));
                    changes.Add(new(d.Span, $"Concept Struct {d.Name!.Text}: {instance.Contract} {{\n{fields}\n}}"));
                }
            }
            else if (alias)
            {
                if (d.Annotation is not ReferenceSyntax || d.Body == null || d.Initializer != null || !Plain(d))
                    cache[d] = Error(d,"header","Use Instance name: Contract { ... } or Instance name = base with { ... }. For an untyped layout use Concept Struct.");
                else changes.Add(new(d.Type.Span,"Concept Struct"));
            }
        }
        // Each replacement already contains the lexical renames in its fields.
        if (changes.Count > 0)
        {
            edits.RemoveAll(e => changes.Any(change => Inside(e.Span,change.Span)));
            edits.AddRange(changes);
        }

        // The two normalized tokens of the alias share one authored keyword.
        static bool IsAlias(DeclarationSyntax d) => d.Type.Span == d.Modifiers[0].Span;
        static bool Plain(DeclarationSyntax d) => !d.HasParameterList && d.Type.Arguments.Count == 0 &&
            d.ResultType == null && d.Clauses.Count == 0 && !d.Occurrence;
        static bool Inside(FirmamentV2SourceSpan a, FirmamentV2SourceSpan b) =>
            a.Start >= b.Start && a.Start + a.Length <= b.Start + b.Length;

        string Slice(FieldSyntax field)
        {
            var span = field.Span;
            string text = OriginalSource.Substring(span.Start,span.Length);
            foreach (var e in edits.Where(e => Inside(e.Span,span)).OrderByDescending(e => e.Span.Start))
            {
                int start = e.Span.Start - span.Start;
                text = text.Remove(start,e.Span.Length).Insert(start,e.Text);
            }
            return text;
        }

        InstanceFields? Resolve(DeclarationSyntax d)
        {
            if (cache.TryGetValue(d,out var known)) return known;
            if (resolving.Count >= MaxDepth || !resolving.Add(d))
                return Error(d,"cycle","Use an acyclic instance chain of at most 64 declarations.");
            var result = Bind(d);
            resolving.Remove(d);
            return cache[d] = result;
        }

        InstanceFields? Bind(DeclarationSyntax d)
        {
            if (!Plain(d) || d.Annotation is not (null or ReferenceSyntax))
                return Error(d,"header","Derive a named contract instance without placement or parameters.");
            var annotation = (d.Annotation as ReferenceSyntax)?.Name.Text;
            InstanceFields instance;
            BlockSyntax body;
            bool derived = d.Initializer is WithSyntax;
            if (d.Initializer is WithSyntax w)
            {
                if (d.Body != null || w.Target is not ReferenceSyntax target)
                    return Error(d,"source","Use a named instance followed by one with block.");
                var sources = names[(scopes[d],target.Name.Text)].ToArray();
                if (sources.Length == 0 && d.Annotation == null && !IsAlias(d))
                    return null; // A Template family may be visible in an enclosing scope.
                if (sources is not [var parent])
                    return Error(d,"source",$"Name one typed instance in this scope. For Record data use Static {d.Name!.Text}: RecordType = {target.Name.Text} with {{ ... }}.");
                // A family variant overrides Template arguments. Leave this
                // chain to FirmamentTemplateSyntax, including its diagnostics.
                if (parent.Initializer is SpecializationSyntax)
                {
                    if (IsAlias(d))
                        return Error(d,"family","Use Concept Struct name = family with { ... } to override Template arguments.");
                    return null;
                }
                if (Resolve(parent) is not { } basis) return null;
                if (basis.Depth >= MaxDepth)
                    return Error(d,"cycle","Use an acyclic instance chain of at most 64 declarations.");
                if (annotation != null && annotation != basis.Contract)
                    return Error(d,"contract",$"A variant keeps contract '{basis.Contract}'. Omit the annotation or repeat that contract.");
                instance = new(basis.Contract,new(basis.Fields,StringComparer.Ordinal),basis.Depth + 1);
                body = w.Body;
            }
            else
            {
                if (annotation == null || d.Body == null || d.Initializer != null)
                    return Error(d,"source","The source must declare a contract. Use Instance name: Contract { ... }.");
                instance = new(annotation,new(StringComparer.Ordinal));
                body = d.Body;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var statement in body.Statements)
            {
                if (statement is not FieldSyntax field)
                    return Error(d,"field","Instance variants require named fields.",statement.Span);
                var name = field.Name.Text;
                if (!seen.Add(name)) return Error(d,"duplicate",$"Supply '{name}' once.",field.Name.Span);
                if (derived && !instance.Fields.ContainsKey(name))
                    return Error(d,"unknown",$"Unknown override '{name}'. Available fields: {string.Join(", ",instance.Fields.Keys)}.",field.Name.Span);
                instance.Fields[name] = field;
            }
            return instance;
        }

        InstanceFields? Error(DeclarationSyntax d, string code, string message, FirmamentV2SourceSpan? span = null)
        {
            errors.Add(new("firmament-instance-" + code,"fatal",message,Target:d.Name!.Text)
                { SourceSpan = span ?? d.Span, IsOriginalSource = true, Stage = "Instance binding" });
            return null;
        }
    }

    private const int MaxDepth = 64;
    private sealed record InstanceFields(string Contract, Dictionary<string,FieldSyntax> Fields, int Depth = 1);
}
